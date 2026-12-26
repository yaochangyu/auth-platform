namespace AdminApi.Entities;

// outbox_messages 屬於 identity-api（由其 migration 建立、EmailDispatchWorker 寄送），admin-api 只做 INSERT。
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

    public int MaxRetries { get; set; } = 5;

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }
}
