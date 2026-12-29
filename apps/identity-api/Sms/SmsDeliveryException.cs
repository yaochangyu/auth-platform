namespace IdentityApi.Sms;

/// <summary>
/// 簡訊閘道回覆發送失敗。訊息只含閘道狀態碼，不含收件人與回應本文。
/// </summary>
public sealed class SmsDeliveryException(string gatewayStatusCode)
    : Exception($"三竹簡訊發送失敗 (StatusCode: {gatewayStatusCode})")
{
    public string GatewayStatusCode { get; } = gatewayStatusCode;
}
