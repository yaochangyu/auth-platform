using System.Net;
using MemberApi.Domain;
using MemberApi.Entities;
using MemberApi.Infrastructure.GeoIp;
using MemberApi.Infrastructure.Persistence;

namespace MemberApi.Security;

public static class LoginFailureReasons
{
    public const string InvalidPassword = "invalid-password";
    public const string AccountLocked = "account-locked";
    public const string MemberNotActive = "member-not-active";
    public const string MemberSuspended = "member-suspended";
}

// 寫入登入紀錄：IP 取受信任反向代理解析後的連線來源（#62），完整 IP 屬個資，不寫入日誌。
public class LoginAttemptRecorder(
    IServiceScopeFactory scopeFactory,
    IHttpContextAccessor httpContextAccessor,
    IGeoIpLookup geoIpLookup,
    TimeProvider timeProvider)
{
    public async Task RecordAsync(Guid memberId, string? failureReason, Guid? sessionId, CancellationToken cancellationToken)
    {
        var httpContext = httpContextAccessor.HttpContext;
        var address = httpContext?.Connection.RemoteIpAddress;
        if (address is { IsIPv4MappedToIPv6: true })
        {
            address = address.MapToIPv4();
        }

        var location = address is null ? null : geoIpLookup.Lookup(address);
        var device = UserAgentParser.Parse(httpContext?.Request.Headers.UserAgent.ToString());

        // 用獨立的 DbContext 寫入：呼叫端的 DbContext 可能正追蹤著會員（含鎖定計數），不能被這裡的 SaveChanges 順帶寫入而覆蓋並行請求的結果。
        using var scope = scopeFactory.CreateScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<MemberApiDbContext>();
        dbContext.LoginAttempts.Add(new LoginAttempt
        {
            Id = Guid.NewGuid(),
            MemberId = memberId,
            OccurredAt = timeProvider.GetUtcNow(),
            Succeeded = failureReason is null,
            FailureReason = failureReason,
            Method = "password",
            IpAddress = address?.ToString() ?? "unknown",
            CountryCode = location?.CountryCode,
            City = location?.City,
            DeviceType = device.DeviceType,
            OperatingSystem = device.OperatingSystem,
            Browser = device.Browser,
            SessionId = sessionId,
        });
        await dbContext.SaveChangesAsync(cancellationToken);
    }
}
