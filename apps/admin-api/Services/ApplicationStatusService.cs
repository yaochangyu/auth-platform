using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AdminApi.Contracts;
using AdminApi.Email;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using AuthShared;
using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace AdminApi.Services;

public enum StatusChangeOutcome
{
    Changed,
    NotFound,
    Unchanged,
    InvalidTransition,
    MissingReviewVersion,
    StaleReviewVersion,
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
    IConfiguration configuration,
    TimeProvider timeProvider)
{
    public async Task<StatusChangeExecutionResult> ChangeAsync(
        Guid actorMemberId,
        string clientIp,
        Guid applicationId,
        ApplicationStatus newStatus,
        string? reason,
        string? reviewVersion,
        CancellationToken cancellationToken)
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

        if (newStatus == ApplicationStatus.Suspended && before == ApplicationStatus.PendingReview)
        {
            return new StatusChangeExecutionResult(
                StatusChangeOutcome.InvalidTransition,
                null,
                "待審核的應用程式不可停用，不核准請改用退件。");
        }

        if (before == ApplicationStatus.PendingReview && string.IsNullOrWhiteSpace(reviewVersion))
        {
            return new StatusChangeExecutionResult(StatusChangeOutcome.MissingReviewVersion, null);
        }

        if (newStatus is ApplicationStatus.Active or ApplicationStatus.Rejected && !string.IsNullOrWhiteSpace(reviewVersion))
        {
            var snapshot = await this.LoadReviewSnapshotAsync(application.Id, application.ClientId, cancellationToken);
            var currentVersion = ComputeReviewVersion(application, snapshot);
            if (!string.Equals(reviewVersion, currentVersion, StringComparison.Ordinal))
            {
                return new StatusChangeExecutionResult(
                    StatusChangeOutcome.StaleReviewVersion,
                    null,
                    "內容已更新，請重新確認後再審核。");
            }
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
            // PendingReview -> Active（核准上線）：將待審欄位轉為生效中。
            await this.UpdateClientPropertiesAsync(application.ClientId, pendingApproval: false, suspended: false, cancellationToken);
            await dbContext.ApplicationFieldConsents
                .Where(c => c.ApplicationId == application.Id && c.Stage == MemberConsentFields.StagePending)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Stage, MemberConsentFields.StageApproved), cancellationToken);
            application.FieldChangeStatus = FieldChangeStatus.None;
            application.FieldChangeReviewComment = null;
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

        // 審核結果通知信與狀態同一交易寫入 outbox，由 identity-api 寄送（ADR 0003）。
        if (before == ApplicationStatus.PendingReview && newStatus is ApplicationStatus.Active or ApplicationStatus.Rejected)
        {
            this.EnqueueReviewEmail(application, trimmedReason, now);
        }

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        return new StatusChangeExecutionResult(
            StatusChangeOutcome.Changed,
            new StatusChangeResponse(
                await this.BuildApplicationResponseAsync(application, ownerStatus, cancellationToken),
                breaker));
    }

    public async Task<(StatusChangeOutcome Outcome, AdminApplicationResponse? Application, string? ErrorMessage)> ReviewFieldChangesAsync(
        Guid actorMemberId,
        string clientIp,
        Guid applicationId,
        FieldChangeDecision decision,
        string? reason,
        string? reviewVersion,
        CancellationToken cancellationToken)
    {
        var ownerMemberId = await dbContext.Applications
            .AsNoTracking()
            .Where(item => item.Id == applicationId)
            .Select(item => (Guid?)item.OwnerMemberId)
            .SingleOrDefaultAsync(cancellationToken);
        if (ownerMemberId is null)
        {
            return (StatusChangeOutcome.NotFound, null, null);
        }

        await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from members where id = {ownerMemberId.Value} for share", cancellationToken);
        await dbContext.Database.ExecuteSqlAsync($"select 1 from developer_applications where id = {applicationId} for update", cancellationToken);

        var application = await dbContext.Applications.SingleOrDefaultAsync(item => item.Id == applicationId, cancellationToken);
        if (application is null)
        {
            return (StatusChangeOutcome.NotFound, null, null);
        }

        if (application.Status != ApplicationStatus.Active || application.FieldChangeStatus != FieldChangeStatus.PendingReview)
        {
            return (StatusChangeOutcome.InvalidTransition, null, "只有啟用中且有待審欄位變更的應用程式可執行此審核。");
        }

        var snapshot = await this.LoadReviewSnapshotAsync(application.Id, application.ClientId, cancellationToken);
        var currentVersion = ComputeReviewVersion(application, snapshot);
        if (!string.Equals(reviewVersion, currentVersion, StringComparison.Ordinal))
        {
            return (StatusChangeOutcome.StaleReviewVersion, null, "內容已更新，請重新確認後再審核。");
        }

        var existingConsents = snapshot.FieldConsents;
        var beforeApproved = existingConsents
            .Where(c => c.Stage == MemberConsentFields.StageApproved)
            .Select(c => new { c.Field, c.Required, c.Purpose })
            .ToList();
        var pendingList = existingConsents
            .Where(c => c.Stage == MemberConsentFields.StagePending)
            .Select(c => new { c.Field, c.Required, c.Purpose })
            .ToList();

        var now = timeProvider.GetUtcNow();
        var trimmedReason = string.IsNullOrWhiteSpace(reason) ? null : reason.Trim();
        string auditAction;
        object afterPayload;

        if (decision == FieldChangeDecision.Approve)
        {
            var approvedRows = dbContext.ApplicationFieldConsents
                .Where(a => a.ApplicationId == application.Id && a.Stage == MemberConsentFields.StageApproved);
            await dbContext.ApplicationFieldConsents
                .Where(c => c.ApplicationId == application.Id && c.Stage == MemberConsentFields.StagePending)
                .ExecuteUpdateAsync(s => s.SetProperty(
                    c => c.AddedAt,
                    c => approvedRows.Any(a => a.Field == c.Field)
                        ? approvedRows.Where(a => a.Field == c.Field).Select(a => a.AddedAt).FirstOrDefault()
                        : now), cancellationToken);
            await dbContext.ApplicationFieldConsents
                .Where(c => c.ApplicationId == application.Id && c.Stage == MemberConsentFields.StageApproved)
                .ExecuteDeleteAsync(cancellationToken);
            await dbContext.ApplicationFieldConsents
                .Where(c => c.ApplicationId == application.Id && c.Stage == MemberConsentFields.StagePending)
                .ExecuteUpdateAsync(s => s.SetProperty(c => c.Stage, MemberConsentFields.StageApproved), cancellationToken);
            application.FieldChangeStatus = FieldChangeStatus.None;
            application.FieldChangeReviewComment = trimmedReason;
            auditAction = "application.field_change_approve";
            afterPayload = new { fieldConsents = pendingList };
        }
        else
        {
            application.FieldChangeStatus = FieldChangeStatus.Rejected;
            application.FieldChangeReviewComment = trimmedReason;
            auditAction = "application.field_change_reject";
            afterPayload = new { fieldConsents = beforeApproved, pendingFieldConsents = pendingList };
        }

        application.UpdatedAt = now;
        dbContext.AuditLogs.Add(new AuditLog
        {
            OccurredAt = now,
            ActorMemberId = actorMemberId,
            ClientIp = clientIp,
            Action = auditAction,
            TargetType = "application",
            TargetId = application.Id.ToString(),
            BeforeJson = JsonSerializer.Serialize(new { fieldConsents = beforeApproved }),
            AfterJson = JsonSerializer.Serialize(afterPayload),
            DetailsJson = JsonSerializer.Serialize(new { reason = trimmedReason, clientId = application.ClientId }),
        });

        await dbContext.SaveChangesAsync(cancellationToken);
        await transaction.CommitAsync(cancellationToken);

        var ownerStatus = await dbContext.Database
            .SqlQuery<int?>($"select status as \"Value\" from members where id = {application.OwnerMemberId}")
            .SingleOrDefaultAsync(cancellationToken);

        return (StatusChangeOutcome.Changed, await this.BuildApplicationResponseAsync(application, ownerStatus, cancellationToken), null);
    }

    public async Task<AdminApplicationResponse> BuildApplicationResponseAsync(
        ManagedApplication application,
        int? ownerStatus,
        CancellationToken cancellationToken)
    {
        var snapshot = await this.LoadReviewSnapshotAsync(application.Id, application.ClientId, cancellationToken);
        var version = ComputeReviewVersion(application, snapshot);
        var ownerStatusText = ownerStatus switch { 0 => "Pending", 1 => "Active", _ => "Suspended" };
        return AdminApplicationResponse.From(
            application,
            ownerStatusText,
            snapshot.ClientType,
            snapshot.RedirectUris,
            snapshot.PostLogoutRedirectUris,
            snapshot.Scopes,
            snapshot.FieldConsents,
            version);
    }

    private sealed record ReviewSnapshot(
        OAuthClientType? ClientType,
        IReadOnlyList<string> RedirectUris,
        IReadOnlyList<string> PostLogoutRedirectUris,
        IReadOnlyList<string> Scopes,
        IReadOnlyList<ManagedApplicationFieldConsent> FieldConsents);

    private async Task<ReviewSnapshot> LoadReviewSnapshotAsync(Guid applicationId, string clientId, CancellationToken cancellationToken)
    {
        OAuthClientType? clientType = null;
        IReadOnlyList<string> redirectUris = [];
        IReadOnlyList<string> postLogoutRedirectUris = [];
        IReadOnlyList<string> scopes = [];

        if (await clients.FindByClientIdAsync(clientId, cancellationToken) is { } client)
        {
            clientType = await clients.GetClientTypeAsync(client, cancellationToken) switch
            {
                ClientTypes.Public => OAuthClientType.Public,
                ClientTypes.Confidential => OAuthClientType.Confidential,
                _ => null,
            };
            redirectUris = [.. await clients.GetRedirectUrisAsync(client, cancellationToken)];
            postLogoutRedirectUris = [.. await clients.GetPostLogoutRedirectUrisAsync(client, cancellationToken)];
            scopes =
            [
                .. (await clients.GetPermissionsAsync(client, cancellationToken))
                    .Where(permission => permission.StartsWith(Permissions.Prefixes.Scope, StringComparison.Ordinal))
                    .Select(permission => permission[Permissions.Prefixes.Scope.Length..]),
            ];
        }

        var fieldConsents = await dbContext.ApplicationFieldConsents
            .AsNoTracking()
            .Where(c => c.ApplicationId == applicationId)
            .OrderBy(c => c.Field)
            .ToListAsync(cancellationToken);

        return new ReviewSnapshot(clientType, redirectUris, postLogoutRedirectUris, scopes, fieldConsents);
    }

    private static string ComputeReviewVersion(ManagedApplication application, ReviewSnapshot snapshot)
    {
        var payload = new
        {
            status = application.Status.ToString(),
            name = application.Name,
            description = application.Description,
            contactEmail = application.ContactEmail,
            logoUrl = application.LogoUrl,
            homepageUrl = application.HomepageUrl,
            purpose = application.Purpose,
            organizationName = application.OrganizationName,
            clientType = snapshot.ClientType?.ToString(),
            redirectUris = snapshot.RedirectUris.OrderBy(u => u, StringComparer.Ordinal).ToArray(),
            postLogoutRedirectUris = snapshot.PostLogoutRedirectUris.OrderBy(u => u, StringComparer.Ordinal).ToArray(),
            scopes = snapshot.Scopes.OrderBy(s => s, StringComparer.Ordinal).ToArray(),
            approvedFieldConsents = snapshot.FieldConsents
                .Where(c => c.Stage == MemberConsentFields.StageApproved)
                .OrderBy(c => c.Field, StringComparer.Ordinal)
                .Select(c => new { field = c.Field, required = c.Required, purpose = c.Purpose })
                .ToArray(),
            pendingFieldConsents = snapshot.FieldConsents
                .Where(c => c.Stage == MemberConsentFields.StagePending)
                .OrderBy(c => c.Field, StringComparer.Ordinal)
                .Select(c => new { field = c.Field, required = c.Required, purpose = c.Purpose })
                .ToArray(),
        };

        var json = JsonSerializer.Serialize(payload);
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
    }

    private void EnqueueReviewEmail(ManagedApplication application, string? reason, DateTimeOffset now)
    {
        var developerWebBaseUrl = configuration["Admin:DeveloperWebPublicBaseUrl"] ?? "http://localhost:8092";
        var (subject, body) = application.Status == ApplicationStatus.Active
            ? ReviewEmailMessages.Approved(application.Name, application.ClientId, reason, developerWebBaseUrl, now)
            : ReviewEmailMessages.Rejected(application.Name, reason ?? string.Empty, developerWebBaseUrl, now);

        dbContext.OutboxMessages.Add(new ManagedOutboxMessage
        {
            Id = Guid.NewGuid(),
            ToEmail = application.ContactEmail,
            Subject = subject,
            Body = body,
            FromName = ReviewEmailMessages.FromName,
            CreatedAt = now,
            MaxRetries = ManagedOutboxMessage.NotificationMaxRetries,
        });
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
