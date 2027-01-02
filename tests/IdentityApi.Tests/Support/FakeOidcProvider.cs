using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.IdentityModel.Tokens;

namespace IdentityApi.Tests.Support;

/// <summary>
/// 測試行程內的假 OIDC 提供者：提供 Discovery、JWKS、Token 端點並簽發真實簽章的 id_token。
/// 沒有真的開連接埠——它是 identity-api 對外 HttpClient 的 Primary Handler；瀏覽器那一段（授權頁）由
/// <see cref="Authorize"/> 模擬「使用者在提供者端同意或取消」。
/// </summary>
public sealed class FakeOidcProvider : HttpMessageHandler
{
    public const string Issuer = "https://fake-idp.test/";
    public const string ClientId = "test-google-client-id";
    public const string ClientSecret = "test-google-client-secret";

    private readonly RsaSecurityKey _signingKey = NewKey();
    private readonly RsaSecurityKey _foreignKey = NewKey();
    private readonly ECDsaSecurityKey _ecSigningKey = NewEcKey();
    private readonly ECDsaSecurityKey _ecForeignKey = NewEcKey();
    private readonly Dictionary<string, PendingCode> _codes = [];
    private readonly object _gate = new();

    // 下一次簽發的 id_token 內容與刻意的錯誤。
    public FakeUser User { get; set; } = new("g-default", "default@example.com", true, "預設使用者");

    public IdTokenFault Fault { get; set; } = IdTokenFault.None;

    /// <summary>為 true 時改用 ES256（ECDSA P-256）簽發 id_token，Discovery 與 JWKS 同步宣告 ES256。</summary>
    public bool UseEs256 { get; set; }

    /// <summary>為 true 時要求 /token 請求表單必須包含 id_token_key_type=JWK，否則回 400 invalid_request。</summary>
    public bool RequireIdTokenKeyTypeJwk { get; set; }

    /// <summary>記錄每次 /token 請求收到的表單欄位（不含秘密檢核邏輯，供測試驗證 id_token_key_type 等參數）。</summary>
    public List<IReadOnlyDictionary<string, string>> TokenRequests { get; } = [];

    // 與受測主機共用同一個（可推進的）時鐘：id_token 的 iat／exp 才會和 OpenIddict 驗證時的現在一致。
    public Func<DateTimeOffset> Clock { get; set; } = () => DateTimeOffset.UtcNow;

    public Uri AuthorizationEndpoint { get; } = new(Issuer + "authorize");

    /// <summary>模擬瀏覽器在提供者端完成授權：回傳要導回本站回呼端點的網址（帶 code 與 state，或 error 與 state）。</summary>
    public Uri Authorize(Uri authorizeUrl, bool consent = true)
    {
        var query = QueryHelpers.ParseQuery(authorizeUrl.Query);
        var redirectUri = query["redirect_uri"].ToString();
        var state = query["state"].ToString();
        if (query["client_id"] != ClientId)
        {
            throw new InvalidOperationException($"授權網址的 client_id 不正確：{query["client_id"]}");
        }

        if (!consent)
        {
            return new Uri(QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?> { ["error"] = "access_denied", ["state"] = state }));
        }

        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        lock (this._gate)
        {
            this._codes[code] = new PendingCode(query["nonce"].ToString(), query["code_challenge"].ToString(), redirectUri, this.User, this.Fault);
        }

        return new Uri(QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?> { ["code"] = code, ["state"] = state }));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Get && path == "/.well-known/openid-configuration")
        {
            return Json(new Dictionary<string, object?>
            {
                ["issuer"] = Issuer,
                ["authorization_endpoint"] = this.AuthorizationEndpoint.ToString(),
                ["token_endpoint"] = Issuer + "token",
                ["jwks_uri"] = Issuer + "jwks",
                ["response_types_supported"] = new[] { "code" },
                ["subject_types_supported"] = new[] { "public" },
                ["id_token_signing_alg_values_supported"] = new[] { this.UseEs256 ? "ES256" : "RS256" },
                ["scopes_supported"] = new[] { "openid", "email", "profile" },
                ["grant_types_supported"] = new[] { "authorization_code" },
                ["code_challenge_methods_supported"] = new[] { "S256" },
                ["token_endpoint_auth_methods_supported"] = new[] { "client_secret_basic", "client_secret_post" },
            });
        }

        if (request.Method == HttpMethod.Get && path == "/jwks")
        {
            if (this.UseEs256)
            {
                var ecJwk = JsonWebKeyConverter.ConvertFromECDsaSecurityKey(this._ecSigningKey);
                return Json(new { keys = new[] { new { kty = ecJwk.Kty, use = "sig", alg = "ES256", crv = ecJwk.Crv, kid = ecJwk.Kid, x = ecJwk.X, y = ecJwk.Y } } });
            }

            var jwk = JsonWebKeyConverter.ConvertFromRSASecurityKey(this._signingKey);
            return Json(new { keys = new[] { new { kty = jwk.Kty, use = "sig", alg = "RS256", kid = jwk.Kid, n = jwk.N, e = jwk.E } } });
        }

        if (request.Method == HttpMethod.Post && path == "/token")
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            lock (this._gate)
            {
                this.TokenRequests.Add(form.ToDictionary(pair => pair.Key, pair => pair.Value.ToString()));
            }

            return this.IssueToken(request, form);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage IssueToken(HttpRequestMessage request, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        if (!this.ClientAuthenticated(request, form))
        {
            return Json(new { error = "invalid_client" }, HttpStatusCode.Unauthorized);
        }

        if (this.RequireIdTokenKeyTypeJwk && (!form.TryGetValue("id_token_key_type", out var keyType) || keyType.ToString() != "JWK"))
        {
            return Json(new { error = "invalid_request", error_description = "missing id_token_key_type=JWK" }, HttpStatusCode.BadRequest);
        }

        PendingCode? pending;
        lock (this._gate)
        {
            this._codes.Remove(form["code"].ToString(), out pending);
        }

        if (pending is null || pending.RedirectUri != form["redirect_uri"].ToString() || !PkceMatches(form["code_verifier"].ToString(), pending.CodeChallenge))
        {
            return Json(new { error = "invalid_grant" }, HttpStatusCode.BadRequest);
        }

        var now = this.Clock();
        var claims = new List<Claim> { new("sub", pending.User.Subject) };
        if (pending.User.Email is not null)
        {
            claims.Add(new Claim("email", pending.User.Email));
            if (!pending.User.OmitEmailVerified)
            {
                claims.Add(new Claim("email_verified", pending.User.EmailVerified ? "true" : "false", ClaimValueTypes.Boolean));
            }
        }

        if (pending.User.Name is not null)
        {
            claims.Add(new Claim("name", pending.User.Name));
        }

        claims.Add(new Claim("nonce", pending.Fault == IdTokenFault.WrongNonce ? "not-the-nonce-you-sent" : pending.Nonce));
        SigningCredentials credentials = this.UseEs256
            ? new SigningCredentials(pending.Fault == IdTokenFault.UnpublishedSigningKey ? this._ecForeignKey : this._ecSigningKey, SecurityAlgorithms.EcdsaSha256)
            : new SigningCredentials(pending.Fault == IdTokenFault.UnpublishedSigningKey ? this._foreignKey : this._signingKey, SecurityAlgorithms.RsaSha256);
        var token = new JwtSecurityToken(
            Issuer,
            pending.Fault == IdTokenFault.WrongAudience ? "someone-else" : ClientId,
            claims,
            now.UtcDateTime.AddSeconds(-1),
            now.UtcDateTime.AddMinutes(10),
            credentials);
        token.Payload["iat"] = now.ToUnixTimeSeconds();

        return Json(new
        {
            access_token = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)),
            token_type = "Bearer",
            expires_in = 3600,
            id_token = new JwtSecurityTokenHandler().WriteToken(token),
        });
    }

    private bool ClientAuthenticated(HttpRequestMessage request, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        if (request.Headers.Authorization is { Scheme: "Basic", Parameter: { } basic })
        {
            var pair = Encoding.UTF8.GetString(Convert.FromBase64String(basic)).Split(':', 2);
            return Uri.UnescapeDataString(pair[0].Replace('+', ' ')) == ClientId && Uri.UnescapeDataString(pair[1].Replace('+', ' ')) == ClientSecret;
        }

        return form["client_id"] == ClientId && form["client_secret"] == ClientSecret;
    }

    private static bool PkceMatches(string verifier, string challenge) =>
        challenge.Length > 0 && Base64UrlEncoder.Encode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier))) == challenge;

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static RsaSecurityKey NewKey()
    {
        var key = new RsaSecurityKey(RSA.Create(2048));
        key.KeyId = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
        return key;
    }

    private static ECDsaSecurityKey NewEcKey()
    {
        var key = new ECDsaSecurityKey(ECDsa.Create(ECCurve.NamedCurves.nistP256));
        key.KeyId = Base64UrlEncoder.Encode(key.ComputeJwkThumbprint());
        return key;
    }

    private sealed record PendingCode(string Nonce, string CodeChallenge, string RedirectUri, FakeUser User, IdTokenFault Fault);
}

public sealed record FakeUser(string Subject, string? Email, bool EmailVerified, string? Name, bool OmitEmailVerified = false);

public enum IdTokenFault
{
    None,
    WrongNonce,
    UnpublishedSigningKey,
    WrongAudience,
}
