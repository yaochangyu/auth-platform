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
    OwnerSuspended,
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
        var ownerMemberId = await dbContext.Applications
            .AsNoTracking()
            .Where(item => item.Id == applicationId)
            .Select(item => (Guid?)item.OwnerMemberId)
            .SingleOrDefaultAsync(cancellationToken);
        if (ownerMemberId is null)
        {
            return new StatusChangeExecutionResult(StatusChangeOutcome.NotFound, null);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);

        // 鎖定順序必須與會員停權一致（會員列 → 應用列），避免兩邊並發時互鎖或漏斷路。
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {ownerMemberId.Value} for share", cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from developer_applications where id = {applicationId} for update", cancellationToken);

        var application = await dbContext.Applications.SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken);
        if (application is null)
        {
            return new StatusChangeExecutionResult(StatusChangeOutcome.NotFound, null);
        }

        var ownerStatus = await dbContext.Database
            .SqlQuery<int?>($"select status as \"Value\" from members where id = {application.OwnerMemberId}")
            .SingleOrDefaultAsync(cancellationToken);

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

        if (newStatus == ApplicationStatus.Active && ownerStatus != 1)
        {
            return new StatusChangeExecutionResult(
                StatusChangeOutcome.OwnerSuspended,
                null,
                "擁有者已停權，無法核准或取消停用應用程式。");
        }

        var now = timeProvider.GetUtcNow();
        CircuitBreakerResult? breaker = null;
        string auditAction;
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();

        if (newStatus == ApplicationStatus.Suspended)
        {
            var counts = await ApplicationCircuitBreaker.TripAsync(
                dbContext, clients, authorizations, tokens, application.Id, application.ClientId, now, cancellationToken);
            breaker = new CircuitBreakerResult(counts.RevokedApiKeys, counts.RevokedAuthorizations, counts.RevokedTokens);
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
            DetailsJson = newStatus == ApplicationStatus.Suspended && breaker is not null
                ? ApplicationCircuitBreaker.BuildSuspendAuditDetailsJson(
                    trimmedReason,
                    application.ClientId,
                    new CircuitBreakerCounts(breaker.RevokedApiKeys, breaker.RevokedAuthorizations, breaker.RevokedTokens))
                : JsonSerializer.Serialize(new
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

        var ownerStatusText = ownerStatus switch { 0 => "Pending", 1 => "Active", _ => "Suspended" };
        return new StatusChangeExecutionResult(
            StatusChangeOutcome.Changed,
            new StatusChangeResponse(AdminApplicationResponse.From(application, ownerStatusText), breaker));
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

    private async Task UpdateClientPropertiesAsync(
        string clientId,
        bool? pendingApproval,
        bool? suspended,
        CancellationToken cancellationToken)
    {
        if (await clients.FindByClientIdAsync(clientId, cancellationToken) is { } client)
        {
            await ApplicationCircuitBreaker.UpdateClientPropertiesAsync(clients, client, pendingApproval, suspended, cancellationToken);
        }
    }
}
