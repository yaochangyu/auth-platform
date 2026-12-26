using AdminApi.Contracts;
using AdminApi.Infrastructure;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace AdminApi.Controllers;

[ApiController]
[Route("api/v1/admin/failed-emails")]
[Authorize(Policy = AuthPolicies.Admin)]
public class FailedEmailsController(AdminApiDbContext dbContext) : ControllerBase
{
    private const int MaxPageSize = 100;

    [HttpGet]
    [ProducesResponseType(typeof(FailedEmailListResponse), StatusCodes.Status200OK)]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int pageSize = 50,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        pageSize = Math.Clamp(pageSize, 1, MaxPageSize);

        // 正常寄送中的信（AttemptCount 已加、尚無失敗紀錄）不列出
        var query = dbContext.OutboxMessages.AsNoTracking()
            .Where(message => message.ProcessedAt == null && (message.RetryCount > 0 || message.AttemptCount >= message.MaxRetries));

        var total = await query.CountAsync(cancellationToken);
        // 只投影契約欄位：內文與錯誤訊息不讀出；identity-api 寫入的 from_name 為 NULL，也不能讀整個實體
        var items = await query
            .OrderByDescending(message => message.CreatedAt).ThenByDescending(message => message.Id)
            .Skip((int)Math.Min((page - 1L) * pageSize, int.MaxValue)).Take(pageSize)
            .Select(message => new FailedEmailResponse(
                message.Id,
                message.ToEmail,
                message.Subject,
                message.RetryCount >= message.MaxRetries || message.AttemptCount >= message.MaxRetries ? "Exhausted" : "Retrying",
                message.AttemptCount,
                message.MaxRetries,
                message.CreatedAt,
                message.LastAttemptAt))
            .ToListAsync(cancellationToken);

        return this.Ok(new FailedEmailListResponse(items, total, page, pageSize));
    }
}
