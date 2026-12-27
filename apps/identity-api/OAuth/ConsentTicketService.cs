using System.Collections.Concurrent;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;

namespace IdentityApi.OAuth;

/// <summary>授權上下文，以 Data Protection 加密簽章後作為 consent_id，前端無法讀取或竄改。</summary>
public record ConsentTicket(
    Guid Id,
    Guid MemberId,
    string ClientId,
    string RedirectUri,
    string? State,
    string[] Scopes,
    string AuthorizeQuery,
    DateTimeOffset ExpiresAt,
    ApprovedAppField[] ApprovedFields);

public class ConsentTicketService(IDataProtectionProvider dataProtection, TimeProvider timeProvider)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(5);

    private readonly IDataProtector _protector = dataProtection.CreateProtector("AuthServer.ConsentTicket.v2");

    // ponytail: 已使用清單存在記憶體，多實例部署或重啟後同一張票（5 分鐘內）可能被再次使用；
    // 此時仍需有效 Session 與 PKCE 才能取得 Code，風險有限，需要時改存資料庫。
    private readonly ConcurrentDictionary<Guid, DateTimeOffset> _consumed = new();

    public string Issue(
        Guid memberId,
        string clientId,
        string redirectUri,
        string? state,
        string[] scopes,
        string authorizeQuery,
        ApprovedAppField[] approvedFields)
    {
        var ticket = new ConsentTicket(
            Guid.NewGuid(), memberId, clientId, redirectUri, state, scopes, authorizeQuery, timeProvider.GetUtcNow() + Lifetime, approvedFields);
        var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(ticket);
        using var output = new MemoryStream();
        using (var brotli = new BrotliStream(output, CompressionLevel.Optimal, leaveOpen: true))
        {
            brotli.Write(jsonBytes);
        }

        return WebEncoders.Base64UrlEncode(this._protector.Protect(output.ToArray()));
    }

    // 偽造、竄改、過期一律回傳 null，不區分原因以免洩漏資訊。
    public ConsentTicket? Read(string consentId)
    {
        try
        {
            var compressed = this._protector.Unprotect(WebEncoders.Base64UrlDecode(consentId));
            using var input = new MemoryStream(compressed);
            using var brotli = new BrotliStream(input, CompressionMode.Decompress);
            var ticket = JsonSerializer.Deserialize<ConsentTicket>(brotli);
            return ticket is { ApprovedFields: not null } && ticket.ExpiresAt > timeProvider.GetUtcNow() ? ticket : null;
        }
        catch (Exception ex) when (ex is CryptographicException or JsonException or FormatException or InvalidDataException or InvalidOperationException)
        {
            return null;
        }
    }

    public bool TryConsume(ConsentTicket ticket)
    {
        var now = timeProvider.GetUtcNow();
        foreach (var expired in this._consumed.Where(pair => pair.Value <= now).Select(pair => pair.Key))
        {
            this._consumed.TryRemove(expired, out _);
        }

        return this._consumed.TryAdd(ticket.Id, ticket.ExpiresAt);
    }
}
