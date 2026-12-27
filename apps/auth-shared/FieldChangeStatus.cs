namespace AuthShared;

/// <summary>已上線應用程式欄位設定變更的審核狀態。</summary>
public enum FieldChangeStatus
{
    None = 0,
    PendingReview = 1,
    Rejected = 2,
}
