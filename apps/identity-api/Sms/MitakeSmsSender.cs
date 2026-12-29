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

        // 失敗一律往外拋，由呼叫端記唯一一筆日誌；此處拋出的例外不可含手機號碼與回應本文
        using var content = new FormUrlEncodedContent(parameters);
        var response = await httpClient.PostAsync(_options.EndpointUrl, content, cancellationToken);
        response.EnsureSuccessStatusCode();

        var responseBody = await response.Content.ReadAsStringAsync(cancellationToken);

        // 三竹標準回應檢核：statuscode=1 代表已成功寫入主機佇列排程發送，statuscode=0 代表已立即送出
        var match = StatusCodeRegex().Match(responseBody);
        var statusCode = match.Success ? match.Groups[1].Value : "unknown";
        if (statusCode is not ("0" or "1"))
        {
            throw new SmsDeliveryException(statusCode);
        }

        logger.LogInformation("成功透過三竹簡訊發送簡訊 (StatusCode: {Code})", statusCode);
    }

    [GeneratedRegex(@"(?im)^statuscode\s*=\s*([0-9a-zA-Z]+)")]
    private static partial Regex StatusCodeRegex();
}
