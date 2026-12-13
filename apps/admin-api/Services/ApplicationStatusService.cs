using System.Text.Json;
using AdminApi.Contracts;
using AdminApi.Email;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using AuthShared;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;

namespace AdminApi.Services;

public enum StatusChangeOutcome
{
    Changed,
    NotFound,
    Unchanged,
    InvalidTransition,
}

public record StatusChangeExecutionResult(
    StatusChangeOutcome Outcome,
    StatusChangeResponse? Result,
    string? ErrorMessage = null);

// 應用專案審核狀態切換與緊急斷路器。所有動作與稽核紀錄在同一個資料庫交易內，任何一步失敗就全部回復。
public class ApplicationStatusService(
    AdminApiDbContext dbContext,
    IOpenIddictApplicationManager clients,
    IOpenIddictAuthorizationManager authorizations,
    IOpenIddictTokenManager tokens,
    IApplicationReviewEmailSender emailSender,
    ILogger<ApplicationStatusService> logger,
    TimeProvider timeProvider)
{
    public async Task<StatusChangeExecutionResult> ChangeAsync(
        Guid actorMemberId, string clientIp, Guid applicationId, ApplicationStatus newStatus, string? reason, CancellationToken cancellationToken)
    {
        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 先鎖定該專案的資料列直到交易結束：兩位管理員同時操作同一專案時，後到的會等前一個完成，
        // 再讀到已變更的狀態而回 Unchanged，不會重複斷路或讓 Client 標記與狀態不一致。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from developer_applications where id = {applicationId} for update", cancellationToken);

        var application = await dbContext.Applications.SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken);
        if (application is null)
        {
            return new StatusChangeExecutionResult(StatusChangeOutcome.NotFound, null);
        }

        var before = application.Status;
        if (before == newStatus)
        {
            return new StatusChangeExecutionResult(StatusChangeOutcome.Unchanged, null);
        }

        if (before == ApplicationStatus.Rejected)
        {
            return new StatusChangeExecutionResult(
                StatusChangeOutcome.InvalidTransition,
                null,
                "已退件的申請單需由申請人修改並重新送審後才能審核。");
        }

        if (newStatus == ApplicationStatus.Rejected && before != ApplicationStatus.PendingReview)
        {
            return new StatusChangeExecutionResult(
                StatusChangeOutcome.InvalidTransition,
                null,
                "只有待審核的申請單可以退件。");
        }

        var now = timeProvider.GetUtcNow();
        CircuitBreakerResult? breaker = null;
        string auditAction;
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        if (newStatus == ApplicationStatus.Suspended)
        {
            breaker = await this.TripAsync(application, now, cancellationToken);
            auditAction = "application.suspend";
        }
        else if (newStatus == ApplicationStatus.Rejected)
        {
            await this.UpdateClientPropertiesAsync(application.ClientId, pendingApproval: true, suspended: null, cancellationToken);
            application.ReviewComment = trimmedReason;
            application.ReviewedAt = now;
            auditAction = "application.reject";
        }
        else if (before == ApplicationStatus.PendingReview)
        {
            // PendingReview -> Active（核准上線）
            await this.UpdateClientPropertiesAsync(application.ClientId, pendingApproval: false, suspended: false, cancellationToken);
            application.ReviewComment = trimmedReason;
            application.ReviewedAt = now;
            auditAction = "application.approve";
        }
        else
        {
            // Suspended -> Active（取消停用）：只解除 Client 的停用標記，已作廢的授權、Token 與 API Key 不會復原。
            await this.UpdateClientPropertiesAsync(application.ClientId, pendingApproval: false, suspended: false, cancellationToken);
            auditAction = "application.activate";
        }

        application.Status = newStatus;
        application.UpdatedAt = now;

        dbContext.AuditLogs.Add(new AuditLog
        {
            OccurredAt = now,
            ActorMemberId = actorMemberId,
            ClientIp = clientIp,
            Action = auditAction,
            TargetType = "application",
            TargetId = application.Id.ToString(),
            BeforeJson = JsonSerializer.Serialize(new { status = before.ToString() }),
            AfterJson = JsonSerializer.Serialize(new { status = newStatus.ToString() }),
            DetailsJson = JsonSerializer.Serialize(new
            {
                reason = trimmedReason,
                clientId = application.ClientId,
                revokedApiKeys = breaker?.RevokedApiKeys,
                revokedAuthorizations = breaker?.RevokedAuthorizations,
                revokedTokens = breaker?.RevokedTokens,
            }),
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        await this.SendReviewEmailSafelyAsync(before, newStatus, application, trimmedReason, cancellationToken);

        return new StatusChangeExecutionResult(
            StatusChangeOutcome.Changed,
            new StatusChangeResponse(AdminApplicationResponse.From(application), breaker));
    }

    private async Task SendReviewEmailSafelyAsync(
        ApplicationStatus before,
        ApplicationStatus newStatus,
        ManagedApplication application,
        string? reason,
        CancellationToken cancellationToken)
    {
        if (before != ApplicationStatus.PendingReview)
        {
            return;
        }

        try
        {
            if (newStatus == ApplicationStatus.Active)
            {
                await emailSender.SendApprovedAsync(
                    application.ContactEmail,
                    application.Name,
                    application.ClientId,
                    reason,
                    cancellationToken);
            }
            else if (newStatus == ApplicationStatus.Rejected)
            {
                await emailSender.SendRejectedAsync(
                    application.ContactEmail,
                    application.Name,
                    reason ?? string.Empty,
                    cancellationToken);
            }
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "審核結果已提交，但寄送通知信至 {ContactEmail} 失敗。", application.ContactEmail);
        }
    }

    private async Task<CircuitBreakerResult> TripAsync(ManagedApplication application, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var revokedKeys = await dbContext.ApiKeys
            .Where(key => key.ApplicationId == application.Id && key.RevokedAt == null)
            .ExecuteUpdateAsync(setters => setters.SetProperty(key => key.RevokedAt, now), cancellationToken);

        long revokedAuthorizations = 0;
        long revokedTokens = 0;
        if (await clients.FindByClientIdAsync(application.ClientId, cancellationToken) is { } client)
        {
            // 尚未設定 OAuth Client 的專案沒有授權與 Token 可撤銷。
            var clientId = (await clients.GetIdAsync(client, cancellationToken))!;
            revokedAuthorizations = await authorizations.RevokeByApplicationIdAsync(clientId, cancellationToken);
            revokedTokens = await tokens.RevokeByApplicationIdAsync(clientId, cancellationToken);
            await this.UpdateClientPropertiesAsync(client, pendingApproval: null, suspended: true, cancellationToken);
        }

        return new CircuitBreakerResult(revokedKeys, revokedAuthorizations, revokedTokens);
    }

    private async Task UpdateClientPropertiesAsync(
        string clientId,
        bool? pendingApproval,
        bool? suspended,
        CancellationToken cancellationToken)
    {
        if (await clients.FindByClientIdAsync(clientId, cancellationToken) is { } client)
        {
            await this.UpdateClientPropertiesAsync(client, pendingApproval, suspended, cancellationToken);
        }
    }

    // 控制 OpenIddict Client 的審核與停用標記；auth-server 據此決定是否允許授權／換票。
    private async Task UpdateClientPropertiesAsync(
        object client,
        bool? pendingApproval,
        bool? suspended,
        CancellationToken cancellationToken)
    {
        var descriptor = new OpenIddictApplicationDescriptor();
        await clients.PopulateAsync(descriptor, client, cancellationToken);

        if (pendingApproval == true)
        {
            descriptor.Properties[ClientProperties.PendingApproval] = JsonSerializer.SerializeToElement(true);
        }
        else if (pendingApproval == false)
        {
            descriptor.Properties.Remove(ClientProperties.PendingApproval);
        }

        if (suspended == true)
        {
            descriptor.Properties[ClientProperties.Suspended] = JsonSerializer.SerializeToElement(true);
        }
        else if (suspended == false)
        {
            descriptor.Properties.Remove(ClientProperties.Suspended);
        }

        await clients.UpdateAsync(client, descriptor, cancellationToken);
    }
}
