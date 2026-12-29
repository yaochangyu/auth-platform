namespace IdentityApi.Sms;

/// <summary>
/// 表示簡訊閘道回傳明確失敗狀態或拒絕發送的可預期異常。
/// </summary>
public sealed class SmsDeliveryException : Exception
{
    public SmsDeliveryException()
    {
    }

    public SmsDeliveryException(string message)
        : base(message)
    {
    }

    public SmsDeliveryException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
