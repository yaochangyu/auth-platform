namespace AuthShared;

/// <summary>第三方應用程式可申請的會員資料欄位代碼與階段常數。</summary>
public static class MemberConsentFields
{
    public const string Nickname = "nickname";
    public const string Email = "email";
    public const string Birthday = "birthday";
    public const string Education = "education";
    public const string JobTitle = "job_title";
    public const string Address = "address";
    public const string PhoneNumber = "phone_number";

    public const string StageApproved = "approved";
    public const string StagePending = "pending";

    public static readonly IReadOnlyList<string> All =
    [
        Nickname,
        Email,
        Birthday,
        Education,
        JobTitle,
        Address,
        PhoneNumber,
    ];
}

/// <summary>已上線應用程式欄位設定變更的審核狀態。</summary>
public enum FieldChangeStatus
{
    None = 0,
    PendingReview = 1,
    Rejected = 2,
}
