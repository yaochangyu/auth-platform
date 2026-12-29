using AuthShared;
using DeveloperApi.Contracts;
using DeveloperApi.Entities;
using DeveloperApi.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace DeveloperApi.Repositories;

// Application Ownership 的隔離邊界：每個查詢都必須帶擁有者 MemberId，呼叫端無法繞過。
public class ApplicationRepository(DeveloperApiDbContext dbContext)
{
    public Task<IDbContextTransaction> BeginTransactionAsync(CancellationToken cancellationToken) =>
        dbContext.Database.BeginTransactionAsync(cancellationToken);

    public Task<List<DeveloperApplication>> ListAsync(Guid ownerMemberId, CancellationToken cancellationToken) =>
        dbContext.Applications
            .AsNoTracking()
            .Where(application => application.OwnerMemberId == ownerMemberId)
            .OrderByDescending(application => application.CreatedAt)
            .ToListAsync(cancellationToken);

    public Task<DeveloperApplication?> FindAsync(Guid ownerMemberId, Guid applicationId, CancellationToken cancellationToken) =>
        dbContext.Applications.SingleOrDefaultAsync(
            application => application.Id == applicationId && application.OwnerMemberId == ownerMemberId, cancellationToken);

    // 必須在交易內呼叫：先以 FOR SHARE 鎖住應用列再讀狀態，避免與停用／斷路並行時讀到舊的 Active 而漏作廢。
    public async Task<DeveloperApplication?> FindForShareAsync(Guid ownerMemberId, Guid applicationId, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"select 1 from developer_applications where id = {applicationId} and owner_member_id = {ownerMemberId} for share",
            cancellationToken);
        return await this.FindAsync(ownerMemberId, applicationId, cancellationToken);
    }

    // 必須在交易內呼叫：先以 FOR UPDATE 鎖住應用列再讀最新狀態，避免與核准／重送並行時覆蓋最新結果。
    public async Task<DeveloperApplication?> FindForUpdateAsync(Guid ownerMemberId, Guid applicationId, CancellationToken cancellationToken)
    {
        await dbContext.Database.ExecuteSqlAsync(
            $"select 1 from developer_applications where id = {applicationId} and owner_member_id = {ownerMemberId} for update",
            cancellationToken);
        return await this.FindAsync(ownerMemberId, applicationId, cancellationToken);
    }

    public void Add(DeveloperApplication application) => dbContext.Applications.Add(application);

    public Task<List<DeveloperApplicationFieldConsent>> ListFieldConsentsAsync(Guid applicationId, CancellationToken cancellationToken) =>
        dbContext.ApplicationFieldConsents
            .AsNoTracking()
            .Where(c => c.ApplicationId == applicationId)
            .OrderBy(c => c.Field)
            .ToListAsync(cancellationToken);

    public async Task<Dictionary<Guid, List<DeveloperApplicationFieldConsent>>> ListFieldConsentsByApplicationIdsAsync(
        IReadOnlyCollection<Guid> applicationIds, CancellationToken cancellationToken)
    {
        if (applicationIds.Count == 0)
        {
            return [];
        }

        var rows = await dbContext.ApplicationFieldConsents
            .AsNoTracking()
            .Where(c => applicationIds.Contains(c.ApplicationId))
            .OrderBy(c => c.Field)
            .ToListAsync(cancellationToken);
        return rows.GroupBy(c => c.ApplicationId).ToDictionary(g => g.Key, g => g.ToList());
    }

    public async Task ShrinkApprovedFieldConsentsAsync(
        Guid applicationId, IReadOnlyList<FieldConsentItem> target, CancellationToken cancellationToken)
    {
        var kept = target.Select(x => x.Field).ToHashSet(StringComparer.Ordinal);
        var optional = target.Where(x => !x.Required).Select(x => x.Field).ToHashSet(StringComparer.Ordinal);
        var approved = dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == applicationId && c.Stage == MemberConsentFields.StageApproved);
        await approved.Where(c => !kept.Contains(c.Field)).ExecuteDeleteAsync(cancellationToken);
        await approved.Where(c => optional.Contains(c.Field))
            .ExecuteUpdateAsync(s => s.SetProperty(c => c.Required, false), cancellationToken);
    }

    public async Task ReplaceStageFieldConsentsAsync(
        Guid applicationId, string stage, IReadOnlyList<FieldConsentItem> items, CancellationToken cancellationToken)
    {
        await dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == applicationId && c.Stage == stage)
            .ExecuteDeleteAsync(cancellationToken);

        foreach (var item in items)
        {
            dbContext.ApplicationFieldConsents.Add(new DeveloperApplicationFieldConsent
            {
                Id = Guid.NewGuid(),
                ApplicationId = applicationId,
                Stage = stage,
                Field = item.Field,
                Required = item.Required,
                Purpose = item.Purpose.Trim(),
            });
        }
    }

    public Task DeleteStageFieldConsentsAsync(Guid applicationId, string stage, CancellationToken cancellationToken) =>
        dbContext.ApplicationFieldConsents
            .Where(c => c.ApplicationId == applicationId && c.Stage == stage)
            .ExecuteDeleteAsync(cancellationToken);

    public Task SaveChangesAsync(CancellationToken cancellationToken) => dbContext.SaveChangesAsync(cancellationToken);

    public async Task<int> CountActiveMembersByClientIdAsync(string clientId, CancellationToken cancellationToken)
    {
        var counts = await this.CountActiveMembersByClientIdsAsync([clientId], cancellationToken);
        return counts.GetValueOrDefault(clientId);
    }

    public async Task<Dictionary<string, int>> CountActiveMembersByClientIdsAsync(
        IReadOnlyCollection<string> clientIds, CancellationToken cancellationToken)
    {
        if (clientIds.Count == 0)
        {
            return [];
        }

        var ids = clientIds.Distinct(StringComparer.Ordinal).ToArray();
        var rows = await dbContext.Database
            .SqlQuery<ActiveMemberCountRow>(
                $"""
                 select a.client_id, count(distinct auth.subject)::int as active_member_count
                 from openiddict_applications a
                 join openiddict_authorizations auth on auth.application_id = a.id
                 where a.client_id = any({ids})
                   and auth.status = 'valid'
                   and auth.type = 'permanent'
                   and auth.subject is not null
                 group by a.client_id
                 """)
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.ClientId, r => r.ActiveMemberCount, StringComparer.Ordinal);
    }

    private sealed class ActiveMemberCountRow
    {
        public required string ClientId { get; set; }
        public int ActiveMemberCount { get; set; }
    }
}
