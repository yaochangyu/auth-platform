using System.Net;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.GeoIp;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Security;

public static class LoginFailureReasons
{
    public const string InvalidPassword = "invalid-password";
    public const string Backoff = "backoff";
    public const string PasswordDisabled = "password-disabled";
    public const string MemberNotActive = "member-not-active";
    public const string MemberSuspended = "member-suspended";
    public const string PasswordExpired = "password-expired";
    public const string InvalidSecondFactor = "invalid-second-factor";
}

// 寫入登入紀錄：IP 取受信任反向代理解析後的連線來源（#62），完整 IP 屬個資，不寫入日誌。
public class LoginAttemptRecorder(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor httpContextAccessor,
    IGeoIpLookup geoIpLookup,
    TimeProvider timeProvider,
    SecurityAudit audit)
{
    public const string NewLocationSubject = "新位置登入通知";

    public async Task RecordAsync(Guid memberId, string? failureReason, Guid? sessionId, CancellationToken cancellationToken, string method = "password")
    {
        var httpContext = httpContextAccessor.HttpContext;
        var address = httpContext?.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        var location = address is null ? null : geoIpLookup.Lookup(address);
        var device = UserAgentParser.Parse(httpContext?.Request.Headers.UserAgent.ToString());

        // 用獨立的 DbContext 寫入：呼叫端的 DbContext 可能正追蹤著會員，不能被這裡的 SaveChanges 順帶寫入而覆蓋並行請求的結果。
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>();
        var now = timeProvider.GetUtcNow();
        var newLocation = failureReason is null
            && NewLocationPolicy.IsNewLocation(
                await this.BaselineAsync(dbContext, memberId, now, cancellationToken), location?.CountryCode, device.DeviceType, device.OperatingSystem);

        dbContext.LoginAttempts.Add(new LoginAttempt
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            OccurredAt = now,
            Succeeded = failureReason is null,
            FailureReason = failureReason,
            Method = method,
            IpAddress = address?.ToString() ?? "unknown",
            CountryCode = location?.CountryCode,
            City = location?.City,
            DeviceType = device.DeviceType,
            OperatingSystem = device.OperatingSystem,
            Browser = device.Browser,
            SessionId = sessionId,
        });

        // 通知與登入紀錄同一次 SaveChanges 提交（Transactional Outbox，ADR 0003）。
        if (newLocation)
        {
            var email = await dbContext.Members.Where(member => member.Id == memberId).Select(member => member.Email).SingleAsync(cancellationToken);
            dbContext.OutboxMessages.Add(new OutboxMessage
            {
                Id = Guid.NewGuid(),
                ToEmail = email,
                Subject = NewLocationSubject,
                Body = BuildNotification(now, address, location, device),
                CreatedAt = now,
                MaxRetries = OutboxMessage.NotificationMaxRetries,
            });
        }

        await dbContext.SaveChangesAsync(cancellationToken);

        if (failureReason is not null)
        {
            await audit.LoginFailedAsync(memberId, failureReason, method, cancellationToken);
        }
    }

    private async Task<List<KnownLogin>> BaselineAsync(IdentityApiDbContext dbContext, Guid memberId, DateTimeOffset now, CancellationToken cancellationToken)
    {
        var since = now - LoginAttemptPolicy.Retention;
        return await dbContext.LoginAttempts
            .AsNoTracking()
            .Where(attempt => attempt.MemberId == memberId && attempt.Succeeded && attempt.OccurredAt >= since)
            .Select(attempt => new KnownLogin(attempt.CountryCode, attempt.DeviceType, attempt.OperatingSystem))
            .ToListAsync(cancellationToken);
    }

    // 純文字信件：地點來自 GeoIP 資料庫，仍去除角括號與換行，避免被當成 HTML（SmtpEmailSender 以 Body 開頭是否為 <html 或 <!doctype html 判斷格式）。
    private static string BuildNotification(DateTimeOffset now, IPAddress? address, GeoLocation? location, DeviceInfo device)
    {
        static string Clean(string? value) => (value ?? string.Empty).Replace("<", string.Empty).Replace(">", string.Empty).ReplaceLineEndings(" ");

        var place = $"{Clean(location?.CountryCode)} {Clean(location?.City)}".Trim();
        return $"您的帳號剛剛有一次新的登入：\n" +
            $"時間：{now.ToOffset(TimeSpan.FromHours(8)):yyyy-MM-dd HH:mm}（台北時間）\n" +
            $"地點：{place}\n" +
            $"裝置：{device.DeviceType}／{device.OperatingSystem}／{device.Browser}\n" +
            $"IP：{address}\n\n" +
            "如果是您本人，不需要處理。如果不是，請立即重設密碼，並到會員中心執行「登出所有裝置」。";
    }
}
