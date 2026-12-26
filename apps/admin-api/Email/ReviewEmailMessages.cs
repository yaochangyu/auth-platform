using System.Globalization;

namespace AdminApi.Email;

// 審核結果通知信的寄件者名稱、主旨與純文字內文。
public static class ReviewEmailMessages
{
    public const string FromName = "Auth Platform 審查中心";

    public static (string Subject, string Body) Approved(
        string applicationName, string clientId, string? reviewComment, string developerWebBaseUrl, DateTimeOffset reviewedAt)
    {
        var note = string.IsNullOrWhiteSpace(reviewComment) ? string.Empty : $"審核備註：{reviewComment}\n";
        var body =
            $"您好，\n\n您申請的應用程式「{applicationName}」已通過平台管理員審核並核准上線！\n" +
            $"Client ID：{clientId}\n" +
            $"{FormatReviewedAt(reviewedAt)}\n" +
            note +
            $"\n請前往開發者後台發行 Client Secret 或建立 API Key 開始串接：\n{developerWebBaseUrl.TrimEnd('/')}/apps\n";

        return ($"【核准通知】應用程式「{applicationName}」已通過審核", body);
    }

    public static (string Subject, string Body) Rejected(
        string applicationName, string rejectionReason, string developerWebBaseUrl, DateTimeOffset reviewedAt)
    {
        var body =
            $"您好，\n\n您申請的應用程式「{applicationName}」未通過此次審核，已被退回修正。\n" +
            $"{FormatReviewedAt(reviewedAt)}\n" +
            $"退件原因：{rejectionReason}\n\n" +
            $"請前往開發者後台修改申請資料與 OAuth 設定後重新送出審核：\n{developerWebBaseUrl.TrimEnd('/')}/apps\n";

        return ($"【退件通知】應用程式「{applicationName}」需修改後重新送審", body);
    }

    private static string FormatReviewedAt(DateTimeOffset reviewedAt) =>
        $"審核時間：{reviewedAt.ToOffset(TimeSpan.FromHours(8)).ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture)}（台北時間）";
}
