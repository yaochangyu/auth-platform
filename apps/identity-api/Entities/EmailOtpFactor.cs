namespace IdentityApi.Entities;

// ADR-0012：會員已綁定 Email 驗證碼作為第二因子。每位會員最多一筆。
public class EmailOtpFactor
{
    public Guid MemberId { get; set; }

    public DateTimeOffset EnabledAt { get; set; }
}
