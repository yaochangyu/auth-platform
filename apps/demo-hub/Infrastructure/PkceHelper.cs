using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace DemoHub.Infrastructure;

public static class PkceHelper
{
    public static string GenerateRandom(int byteLength = 32) =>
        WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(byteLength));

    public static string ComputeChallenge(string codeVerifier)
    {
        var hash = SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier));
        return WebEncoders.Base64UrlEncode(hash);
    }

    public static DecodedJwt? DecodeJwt(string? jwt)
    {
        if (string.IsNullOrWhiteSpace(jwt))
        {
            return null;
        }

        var parts = jwt.Split('.');
        if (parts.Length < 2)
        {
            return null;
        }

        try
        {
            var header = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[0])).RootElement.Clone();
            var payload = JsonDocument.Parse(WebEncoders.Base64UrlDecode(parts[1])).RootElement.Clone();
            return new DecodedJwt(header, payload);
        }
        catch
        {
            return null;
        }
    }
}

public sealed record DecodedJwt(JsonElement Header, JsonElement Payload);
