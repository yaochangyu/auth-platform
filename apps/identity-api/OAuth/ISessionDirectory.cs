namespace IdentityApi.OAuth;

public static class SessionClaims
{
    // 與 identity-api 簽發的 Session Cookie 內的 Session 識別碼 claim 一致。
    public const string SessionIdClaim = "session_id";

    // Token 內綁定 Session 的 claim（只進 Access Token；Code 與 Refresh Token 內部保存）。
    public const string TokenSessionClaim = "sid";
}

// 授權伺服器只檢查、不算活動時讀取 Session 的 Seam（唯讀）。
public interface ISessionDirectory
{
    Task<bool> IsActiveAsync(Guid sessionId, Guid memberId, CancellationToken ct = default);
}
