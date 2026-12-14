using System.Text.Json;
using MemberApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace MemberApi.Repositories;

public class ConnectedAppRepository(MemberApiDbContext dbContext) : IConnectedAppRepository
{
    public async Task<List<ConnectedAppGrant>> FindActiveGrantsAsync(Guid memberId, CancellationToken cancellationToken)
    {
        var subject = memberId.ToString();
        try
        {
            var rows = await dbContext.Database
                .SqlQuery<GrantRow>($"""
                    select a.id as id, app.display_name as display_name, app.client_id as client_id, a.scopes as scopes,
                           a.creation_date as creation_date,
                           (select max(t.creation_date) from openiddict_tokens t where t.authorization_id = a.id) as last_used_at
                    from openiddict_authorizations a
                    join openiddict_applications app on app.id = a.application_id
                    where a.subject = {subject} and a.status = 'valid' and a.type = 'permanent'
                    order by a.creation_date desc
                    """)
                .ToListAsync(cancellationToken);

            return rows
                .Where(row => Guid.TryParse(row.Id, out _))
                .Select(row => new ConnectedAppGrant(
                    Guid.Parse(row.Id),
                    row.DisplayName ?? row.ClientId ?? string.Empty,
                    row.ClientId ?? string.Empty,
                    string.IsNullOrEmpty(row.Scopes) ? [] : JsonSerializer.Deserialize<string[]>(row.Scopes) ?? [],
                    row.CreationDate ?? DateTimeOffset.MinValue,
                    row.LastUsedAt))
                .ToList();
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return [];
        }
    }

    public async Task<bool> RevokeGrantAsync(Guid grantId, Guid memberId, CancellationToken cancellationToken)
    {
        var id = grantId.ToString();
        var subject = memberId.ToString();
        try
        {
            await using var transaction = await dbContext.Database.BeginTransactionAsync(cancellationToken);
            var revoked = await dbContext.Database.ExecuteSqlAsync(
                $"update openiddict_authorizations set status = 'revoked' where id = {id} and subject = {subject} and status = 'valid' and type = 'permanent'",
                cancellationToken);
            if (revoked == 0)
            {
                return false;
            }

            await dbContext.Database.ExecuteSqlAsync(
                $"update openiddict_tokens set status = 'revoked' where authorization_id = {id} and status = 'valid'",
                cancellationToken);
            await transaction.CommitAsync(cancellationToken);
            return true;
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.UndefinedTable)
        {
            return false;
        }
    }

    private sealed class GrantRow
    {
        public string Id { get; set; } = string.Empty;

        public string? DisplayName { get; set; }

        public string? ClientId { get; set; }

        public string? Scopes { get; set; }

        public DateTimeOffset? CreationDate { get; set; }

        public DateTimeOffset? LastUsedAt { get; set; }
    }
}
