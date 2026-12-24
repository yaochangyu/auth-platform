namespace IdentityApi.Entities;

// ADR-0012：伺服器端登入會話。Cookie 只帶 Id，是否有效一律以此表為準。
public class Session
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset LastSeenAt { get; set; }

    public DateTimeOffset? RevokedAt { get; set; }

    // #113：password（含二階段、信任裝置、到期變更）或 social；null 視為 password。
    public string? AuthMethod { get; set; }
}

public static class SessionAuthMethods
{
    public const string Password = "password";
    public const string Social = "social";
}
