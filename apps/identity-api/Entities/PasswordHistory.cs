namespace IdentityApi.Entities;

// #113：用過的密碼雜湊，每位會員最多保留 3 筆。
public class PasswordHistory
{
    public Guid Id { get; set; }

    public Guid MemberId { get; set; }

    public required string PasswordHash { get; set; }

    public DateTimeOffset CreatedAt { get; set; }
}
