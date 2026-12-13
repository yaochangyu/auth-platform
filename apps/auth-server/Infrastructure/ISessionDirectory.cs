namespace AuthServer.Infrastructure;

public static class SessionClaims
{
    // 與 member-api 簽發的 Session Cookie 內的 Session 識別碼 claim 一致。
    public const string SessionIdClaim = "session_id";
}

// auth-server 讀取 member-api 所擁有 Session 的唯一 Seam（唯讀）。
public interface ISessionDirectory
{
    Task<bool> IsActiveAsync(Guid sessionId, Guid memberId, CancellationToken ct = default);
}
