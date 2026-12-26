namespace AdminApi.Entities;

// outbox_messages 屬於 identity-api（由其 migration 建立、EmailDispatchWorker 寄送），admin-api 只做 INSERT 與查詢寄送失敗清單。
public class ManagedOutboxMessage
{
    public Guid Id { get; set; }

    public required string ToEmail { get; set; }

    public required string Subject { get; set; }

    public required string Body { get; set; }

    public required string FromName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public int RetryCount { get; set; }

    public int AttemptCount { get; set; }

    // 通知類信件的上限，需與 identity-api 的 OutboxMessage.NotificationMaxRetries 一致
    public const int NotificationMaxRetries = 35;

    public int MaxRetries { get; set; } = 5;

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }
}
