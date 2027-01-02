using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;

namespace IdentityApi.Handlers;

public sealed class SocialCallbackHandler(IdentityApiDbContext dbContext, TimeProvider timeProvider)
{
    private static readonly TimeSpan CallbackTicketLifetime = TimeSpan.FromMinutes(2);

    public async Task<string> IssueAsync(
        string provider,
        string subject,
        string? email,
        bool emailVerified,
        bool isPrivateEmail,
        string? name,
        string? returnUrl,
        Guid? linkMemberId,
        CancellationToken cancellationToken)
    {
        var ticket = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var tokenHash = HashTicket(ticket);
        var now = timeProvider.GetUtcNow();

        dbContext.SocialCallbackTickets.Add(new SocialCallbackTicket
        {
            Id = Guid.NewGuid(),
            TokenHash = tokenHash,
            Provider = provider,
            Subject = subject,
            Email = email,
            EmailVerified = emailVerified,
            IsPrivateEmail = isPrivateEmail,
            Name = name,
            ReturnUrl = returnUrl,
            LinkMemberId = linkMemberId,
            ExpiresAt = now.Add(CallbackTicketLifetime),
            CreatedAt = now,
        });
        await dbContext.SaveChangesAsync(cancellationToken);
        return ticket;
    }

    public async Task<SocialCallbackTicket?> ConsumeAsync(string provider, string ticket, CancellationToken cancellationToken)
    {
        var tokenHash = HashTicket(ticket);
        var now = timeProvider.GetUtcNow();
        var consumedRows = await dbContext.SocialCallbackTickets
            .FromSqlInterpolated($"""
                UPDATE social_callback_tickets
                SET consumed_at = {now}
                WHERE token_hash = {tokenHash}
                  AND provider = {provider}
                  AND consumed_at IS NULL
                  AND expires_at > {now}
                RETURNING *
                """)
            .AsNoTracking()
            .ToListAsync(cancellationToken);

        return consumedRows.FirstOrDefault();
    }

    // 缺失視為 false；存在但無法解析則保守視為 true，禁止自動綁定。
    public static bool ParseIsPrivateEmail(string? raw) =>
        raw is not null && (!bool.TryParse(raw, out var parsed) || parsed);

    public static string? TryParseAppleUserName(string? userJson)
    {
        if (string.IsNullOrWhiteSpace(userJson))
        {
            return null;
        }

        try
        {
            using var doc = JsonDocument.Parse(userJson);
            if (doc.RootElement.ValueKind != JsonValueKind.Object
                || !doc.RootElement.TryGetProperty("name", out var nameEl)
                || nameEl.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            var first = nameEl.TryGetProperty("firstName", out var f) && f.ValueKind == JsonValueKind.String ? f.GetString()?.Trim() : null;
            var last = nameEl.TryGetProperty("lastName", out var l) && l.ValueKind == JsonValueKind.String ? l.GetString()?.Trim() : null;
            var parts = new[] { first, last }.Where(s => !string.IsNullOrEmpty(s)).ToArray();
            return parts.Length == 0 ? null : string.Join(' ', parts);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string HashTicket(string ticket) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ticket)));
}
