namespace IdentityApi.Entities;

public class OutboxMessage
{
    public Guid Id { get; set; }

    public required string ToEmail { get; set; }

    public required string Subject { get; set; }

    public required string Body { get; set; }

    // 寄件者名稱；NULL 表示用寄送端的 Smtp:FromName
    public string? FromName { get; set; }

    public DateTimeOffset CreatedAt { get; set; }

    public DateTimeOffset? ProcessedAt { get; set; }

    public int RetryCount { get; set; }

    // 寄信前即遞增並存檔的嘗試次數，與寄信例外才遞增的 RetryCount 分離，避免停機取消或寫回失敗時退避失效
    public int AttemptCount { get; set; }

    public int MaxRetries { get; set; } = 5;

    public string? ErrorMessage { get; set; }

    public DateTimeOffset? LastAttemptAt { get; set; }
}
