using System.Text.RegularExpressions;
using Microsoft.Extensions.Options;

namespace IdentityApi.Sms;

public partial class MitakeSmsSender(
    HttpClient httpClient,
    IOptions<MitakeSmsOptions> options,
    ILogger<MitakeSmsSender> logger) : ISmsSender
{
    private readonly MitakeSmsOptions _options = options.Value;

    public async Task SendAsync(string phoneNumber, string message, CancellationToken cancellationToken)
    {
        var parameters = new Dictionary<string, string>
        {
            ["username"] = _options.Username,
            ["password"] = _options.Password,
            ["dstaddr"] = phoneNumber,
            ["smbody"] = message,
        };

        try
        {
            using var content = new FormUrlEncodedContent(parameters);
            var response = await httpClient.PostAsync(_options.EndpointUrl, content, cancellationToken);
            response.EnsureSuccessStatusCode();

            var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

            // 三竹標準回應檢核：statuscode=1 代表已成功寫入主機佇列排程發送，statuscode=0 代表已立即送出
            var match = StatusCodeRegex().Match(responseBody);
            if (match.Success)
            {
                var code = match.Groups[1].Value;
                if (code == "1" || code == "0")
                {
                    logger.LogInformation("成功透過三竹簡訊發送簡訊 (StatusCode: {Code})", code);
                    return;
                }
            }

            var statusCode = match.Success ? match.Groups[1].Value : "unknown";
            logger.LogError("三竹簡訊發送失敗 (StatusCode: {StatusCode})", statusCode);
            throw new SmsDeliveryException($"三竹簡訊發送失敗 (StatusCode: {statusCode})");
        }
        catch (Exception ex) when (ex is not SmsDeliveryException
            && (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested))
        {
            // 不記錄例外物件與原文，避免上游回應或異常訊息夾帶手機號碼等個資
            logger.LogError("調用三竹簡訊 API ({Endpoint}) 發生異常 ({ExceptionType})",
                _options.EndpointUrl, ex.GetType().Name);
            throw;
        }
    }

    [GeneratedRegex(@"(?im)^statuscode\s*=\s*([0-9a-zA-Z]+)")]
    private static partial Regex StatusCodeRegex();
}
