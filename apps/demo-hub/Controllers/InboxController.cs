using System.Text.Json;
using System.Text.RegularExpressions;
using DemoHub.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Options;

namespace DemoHub.Controllers;

[ApiController]
[Route("api/demo/inbox")]
public sealed partial class InboxController(
    IHttpClientFactory httpClientFactory,
    IOptions<DemoHubOptions> options) : ControllerBase
{
    private readonly DemoHubOptions _cfg = options.Value;

    public sealed record EmailInboxItem(
        string Id,
        string To,
        string Subject,
        string CreatedAt,
        string Snippet,
        IReadOnlyList<string> ActionLinks);

    public sealed record SmsInboxItem(
        string Id,
        string To,
        string Message,
        string CreatedAt,
        string? Otp);

    [HttpGet("emails")]
    public async Task<ActionResult<IReadOnlyList<EmailInboxItem>>> ListEmails(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient();
        var mailpit = this._cfg.MailpitBaseUrl.TrimEnd('/');

        using var listRes = await client.GetAsync($"{mailpit}/api/v1/messages?limit=15", cancellationToken);
        if (!listRes.IsSuccessStatusCode)
        {
            return this.Ok(Array.Empty<EmailInboxItem>());
        }

        var listJson = await listRes.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        if (!listJson.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return this.Ok(Array.Empty<EmailInboxItem>());
        }

        var items = new List<EmailInboxItem>();
        foreach (var entry in messages.EnumerateArray().Take(10))
        {
            var id = entry.GetProperty("ID").GetString() ?? string.Empty;
            var subject = entry.TryGetProperty("Subject", out var subjEl) ? subjEl.GetString() ?? string.Empty : string.Empty;
            var createdAt = entry.TryGetProperty("Created", out var crEl) ? crEl.GetString() ?? string.Empty : string.Empty;
            var snippet = entry.TryGetProperty("Snippet", out var snEl) ? snEl.GetString() ?? string.Empty : string.Empty;
            var to = ExtractRecipients(entry);

            var links = new List<string>();
            if (!string.IsNullOrEmpty(id))
            {
                using var detailRes = await client.GetAsync($"{mailpit}/api/v1/message/{id}", cancellationToken);
                if (detailRes.IsSuccessStatusCode)
                {
                    var detail = await detailRes.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
                    var text = detail.TryGetProperty("Text", out var tEl) ? tEl.GetString() ?? string.Empty : string.Empty;
                    var html = detail.TryGetProperty("HTML", out var hEl) ? hEl.GetString() ?? string.Empty : string.Empty;
                    var combined = $"{text}\n{html}";
                    if (!string.IsNullOrWhiteSpace(text))
                    {
                        snippet = text.Trim();
                    }

                    foreach (Match m in LinkRegex().Matches(combined))
                    {
                        var url = m.Value.TrimEnd('.', ',', ')', '"', '\'', '<', '>');
                        if (!links.Contains(url, StringComparer.Ordinal))
                        {
                            links.Add(url);
                        }
                    }
                }
            }

            items.Add(new EmailInboxItem(id, to, subject, createdAt, snippet, links));
        }

        return this.Ok(items);
    }

    [HttpGet("sms")]
    public async Task<ActionResult<IReadOnlyList<SmsInboxItem>>> ListSms(CancellationToken cancellationToken)
    {
        var client = httpClientFactory.CreateClient();
        var smspit = this._cfg.SmspitBaseUrl.TrimEnd('/');

        using var response = await client.GetAsync($"{smspit}/api/v1/messages", cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            return this.Ok(Array.Empty<SmsInboxItem>());
        }

        var json = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        if (!json.TryGetProperty("messages", out var messages) || messages.ValueKind != JsonValueKind.Array)
        {
            return this.Ok(Array.Empty<SmsInboxItem>());
        }

        var items = new List<SmsInboxItem>();
        foreach (var msg in messages.EnumerateArray().Take(15))
        {
            var body = msg.TryGetProperty("message", out var mEl) ? mEl.GetString() ?? string.Empty : string.Empty;
            var otpMatch = OtpRegex().Match(body);
            items.Add(new SmsInboxItem(
                msg.TryGetProperty("id", out var idEl) ? idEl.GetString() ?? string.Empty : string.Empty,
                msg.TryGetProperty("to", out var toEl) ? toEl.GetString() ?? string.Empty : string.Empty,
                body,
                msg.TryGetProperty("createdAt", out var crEl) ? crEl.GetString() ?? string.Empty : string.Empty,
                otpMatch.Success ? otpMatch.Value : null));
        }

        return this.Ok(items);
    }

    private static string ExtractRecipients(JsonElement entry)
    {
        if (!entry.TryGetProperty("To", out var toEl) || toEl.ValueKind != JsonValueKind.Array)
        {
            return string.Empty;
        }

        return string.Join(", ", toEl.EnumerateArray()
            .Select(r => r.TryGetProperty("Address", out var addr) ? addr.GetString() : null)
            .Where(addr => !string.IsNullOrWhiteSpace(addr)));
    }

    [GeneratedRegex(@"https?://[^\s""'<>]+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"\b\d{6}\b")]
    private static partial Regex OtpRegex();
}
