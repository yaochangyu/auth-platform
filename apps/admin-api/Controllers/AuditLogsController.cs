using AdminApi.Contracts;
using AdminApi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AdminApi.Controllers;

[ApiController]
[Route("api/v1/admin/audit-logs")]
[Authorize(Policy = AuthPolicies.Admin)]
public class AuditLogsController(AdminApiDbContext dbContext) : ControllerBase
{
    private const int MaxPageSize = 100;

    // 稽核紀錄只提供查詢，沒有任何修改或刪除端點。
    [HttpGet]
    [ProducesResponseType(typeof(AuditLogListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] string? action,
        [FromQuery] string? targetId,
        [FromQuery] Guid? actorMemberId,
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        var query = dbContext.AuditLogs.AsNoTracking()
            .Where(log => action == null || log.Action == action)
            .Where(log => targetId == null || log.TargetId == targetId)
            .Where(log => actorMemberId == null || log.ActorMemberId == actorMemberId);

        var total = await query.CountAsync(cancellationToken);
        var items = await query.OrderByDescending(log => log.Id).Skip((int)Math.Min((page - 1L) * pageSize, int.MaxValue)).Take(pageSize).ToListAsync(cancellationToken);

        var memberIds = items.Select(log => log.ActorMemberId)
            .Concat(items.Where(log => log.TargetType == "member" && Guid.TryParse(log.TargetId, out _))
                .Select(log => Guid.Parse(log.TargetId)))
            .Where(id => id != Guid.Empty)
            .Distinct()
            .ToArray();

        var members = memberIds.Length == 0
            ? new Dictionary<Guid, MemberLookupRow>()
            : await dbContext.Database
                .SqlQuery<MemberLookupRow>(
                    $"""
                     select id, email, auth_source
                     from members
                     where id = any({memberIds})
                     """)
                .ToDictionaryAsync(row => row.Id, cancellationToken);

        var responses = items.Select(log =>
        {
            var actor = members.TryGetValue(log.ActorMemberId, out var a) ? (a.Email, a.AuthSource) : ((string, string)?)null;
            var target = log.TargetType == "member" && Guid.TryParse(log.TargetId, out var targetGuid) && members.TryGetValue(targetGuid, out var t)
                ? (t.Email, t.AuthSource)
                : ((string, string)?)null;
            return AuditLogResponse.From(log, actor, target);
        }).ToList();

        return this.Ok(new AuditLogListResponse(responses, total, page, pageSize));
    }

    private sealed record MemberLookupRow(Guid Id, string Email, string AuthSource);
}
