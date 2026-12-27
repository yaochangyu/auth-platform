using System.Security.Cryptography;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace IdentityApi.Tests.Support;

// 模擬 auth-server 簽發的 Access Token：RS256、iss、sub、以空白分隔的 scope claim。
public static class TestJwtIssuer
{
    public const string Issuer = "https://auth.1111.com.tw";

    public static RsaSecurityKey SigningKey { get; } = new(RSA.Create(2048)) { KeyId = "test-jwt-key" };

    public static string Create(
        Guid memberId,
        string scope = "openid profile",
        TimeSpan? lifetime = null,
        RsaSecurityKey? signingKey = null,
        string? sessionId = null,
        string? role = null,
        string? clientId = null) =>
        CreateWithSubject(memberId.ToString(), scope, lifetime, signingKey, sessionId, role, clientId);

    private static Dictionary<string, object> BuildClaims(string subject, string scope, string? sessionId, string? role, string? clientId)
    {
        var claims = new Dictionary<string, object> { ["sub"] = subject, ["scope"] = scope };
        if (role is not null)
        {
            claims["role"] = role;
        }

        if (sessionId is not null)
        {
            // 與 auth-server 簽發第一方 Access Token 的 sid claim 一致。
            claims["sid"] = sessionId;
        }

        if (clientId is not null)
        {
            claims["client_id"] = clientId;
        }

        return claims;
    }

    public static string CreateWithSubject(
        string subject,
        string scope = "openid profile",
        TimeSpan? lifetime = null,
        RsaSecurityKey? signingKey = null,
        string? sessionId = null,
        string? role = null,
        string? clientId = null)
    {
        var expires = DateTime.UtcNow + (lifetime ?? TimeSpan.FromMinutes(15));
        return new JsonWebTokenHandler().CreateToken(new SecurityTokenDescriptor
        {
            Issuer = Issuer,
            Claims = BuildClaims(subject, scope, sessionId, role, clientId),
            NotBefore = expires.AddMinutes(-15),
            Expires = expires,
            SigningCredentials = new SigningCredentials(signingKey ?? SigningKey, SecurityAlgorithms.RsaSha256),
        });
    }
}
