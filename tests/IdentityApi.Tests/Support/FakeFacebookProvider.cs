using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.WebUtilities;

namespace IdentityApi.Tests.Support;

/// <summary>
/// 測試行程內的假 Facebook OAuth 2.0 提供者：模擬 /dialog/oauth、/oauth/access_token（不回 id_token）與 Graph API /me。
/// </summary>
public sealed class FakeFacebookProvider : HttpMessageHandler
{
    public const string Issuer = "https://fake-facebook.test/";
    public const string ClientId = "test-facebook-client-id";
    public const string ClientSecret = "test-facebook-client-secret";
    public const string DefaultGraphApiVersion = "v22.0";

    private readonly Dictionary<string, PendingCode> _codes = [];
    private readonly Dictionary<string, TokenEntry> _tokens = [];
    private readonly object _gate = new();

    public string GraphApiVersion { get; set; } = DefaultGraphApiVersion;

    public FakeFacebookUser User { get; set; } = new("fb-default", "fb-default@example.com", "Facebook 使用者");

    public FacebookFault Fault { get; set; } = FacebookFault.None;

    public string? LastMeFields { get; private set; }

    public string? LastMeAuthorizationScheme { get; private set; }

    public bool LastMeHadAccessTokenInQuery { get; private set; }

    public string? LastMeAppSecretProof { get; private set; }

    public bool LastMeAppSecretProofValid { get; private set; }

    public Uri AuthorizationEndpoint => new($"{Issuer}{this.GraphApiVersion}/dialog/oauth");

    /// <summary>模擬瀏覽器在 Facebook 授權頁同意或取消，回傳導回本站的 callback 網址。</summary>
    public Uri Authorize(Uri authorizeUrl, bool consent = true)
    {
        var query = QueryHelpers.ParseQuery(authorizeUrl.Query);
        var redirectUri = query["redirect_uri"].ToString();
        var state = query["state"].ToString();
        if (query["client_id"] != ClientId)
        {
            throw new InvalidOperationException($"Facebook 授權網址的 client_id 不正確：{query["client_id"]}");
        }

        if (!consent)
        {
            return new Uri(QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?>
            {
                ["error"] = "access_denied",
                ["state"] = state,
            }));
        }

        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(16));
        lock (this._gate)
        {
            this._codes[code] = new PendingCode(redirectUri, this.User, this.Fault);
        }

        return new Uri(QueryHelpers.AddQueryString(redirectUri, new Dictionary<string, string?>
        {
            ["code"] = code,
            ["state"] = state,
        }));
    }

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        var path = request.RequestUri!.AbsolutePath;
        if (request.Method == HttpMethod.Post && path == $"/{this.GraphApiVersion}/oauth/access_token")
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(cancellationToken));
            return this.IssueAccessToken(request, form);
        }

        if (request.Method == HttpMethod.Get && path == $"/{this.GraphApiVersion}/me")
        {
            return this.HandleMe(request);
        }

        return new HttpResponseMessage(HttpStatusCode.NotFound);
    }

    private HttpResponseMessage IssueAccessToken(HttpRequestMessage request, Dictionary<string, Microsoft.Extensions.Primitives.StringValues> form)
    {
        if (request.Headers.Authorization is { Scheme: var scheme } && string.Equals(scheme, "Basic", StringComparison.OrdinalIgnoreCase))
        {
            return Json(new
            {
                error = new
                {
                    message = "client_secret_basic is not allowed; use client_secret_post.",
                    type = "OAuthException",
                    code = 1,
                },
            }, HttpStatusCode.BadRequest);
        }

        if (!form.TryGetValue("client_id", out var clientId) || clientId.ToString() != ClientId
            || !form.TryGetValue("client_secret", out var clientSecret) || clientSecret.ToString() != ClientSecret)
        {
            return Json(new
            {
                error = new
                {
                    message = "Error validating client secret.",
                    type = "OAuthException",
                    code = 1,
                },
            }, HttpStatusCode.BadRequest);
        }

        if (!form.TryGetValue("grant_type", out var grantType) || grantType.ToString() != "authorization_code")
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid grant_type.",
                    type = "OAuthException",
                    code = 100,
                },
            }, HttpStatusCode.BadRequest);
        }

        PendingCode? pending = null;
        if (form.TryGetValue("code", out var code))
        {
            lock (this._gate)
            {
                this._codes.Remove(code.ToString(), out pending);
            }
        }

        if (pending is null || !form.TryGetValue("redirect_uri", out var redirectUri) || pending.RedirectUri != redirectUri.ToString())
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid authorization code.",
                    type = "OAuthException",
                    code = 100,
                },
            }, HttpStatusCode.BadRequest);
        }

        if (pending.Fault == FacebookFault.TokenEndpointError)
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid verification code format.",
                    type = "OAuthException",
                    code = 100,
                },
            }, HttpStatusCode.BadRequest);
        }

        var accessToken = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(24));
        lock (this._gate)
        {
            this._tokens[accessToken] = new TokenEntry(pending.User, pending.Fault);
        }

        // 純 OAuth 2.0：只回傳 access_token，不回傳 id_token。
        return Json(new
        {
            access_token = accessToken,
            token_type = "Bearer",
            expires_in = 5183944,
        });
    }

    private HttpResponseMessage HandleMe(HttpRequestMessage request)
    {
        var query = QueryHelpers.ParseQuery(request.RequestUri!.Query);
        this.LastMeAuthorizationScheme = request.Headers.Authorization?.Scheme;
        this.LastMeHadAccessTokenInQuery = query.ContainsKey("access_token");
        this.LastMeFields = query.TryGetValue("fields", out var fieldsValue) ? fieldsValue.ToString() : null;
        this.LastMeAppSecretProof = query.TryGetValue("appsecret_proof", out var proofValue) ? proofValue.ToString() : null;
        this.LastMeAppSecretProofValid = false;

        var accessToken = request.Headers.Authorization?.Scheme == "Bearer"
            ? request.Headers.Authorization.Parameter
            : null;
        if (string.IsNullOrEmpty(accessToken))
        {
            return Json(new
            {
                error = new
                {
                    message = "An active access token must be used to query information about the current user.",
                    type = "OAuthException",
                    code = 2500,
                },
            }, HttpStatusCode.Unauthorized);
        }

        TokenEntry? tokenEntry;
        lock (this._gate)
        {
            this._tokens.TryGetValue(accessToken, out tokenEntry);
        }

        if (tokenEntry is null)
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid OAuth access token.",
                    type = "OAuthException",
                    code = 190,
                },
            }, HttpStatusCode.Unauthorized);
        }

        var expectedProof = ComputeAppSecretProof(ClientSecret, accessToken);
        this.LastMeAppSecretProofValid = string.Equals(this.LastMeAppSecretProof, expectedProof, StringComparison.Ordinal);
        if (!this.LastMeAppSecretProofValid)
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid appsecret_proof provided in the API argument",
                    type = "OAuthException",
                    code = 100,
                },
            }, HttpStatusCode.BadRequest);
        }

        if (tokenEntry.Fault == FacebookFault.MeInvalidAppSecretProof)
        {
            return Json(new
            {
                error = new
                {
                    message = "Invalid appsecret_proof provided in the API argument",
                    type = "OAuthException",
                    code = 100,
                },
            }, HttpStatusCode.BadRequest);
        }

        if (tokenEntry.Fault == FacebookFault.MeOAuthException)
        {
            return Json(new
            {
                error = new
                {
                    message = "Error validating access token",
                    type = "OAuthException",
                    code = 190,
                },
            }, HttpStatusCode.Unauthorized);
        }

        var payload = new Dictionary<string, object?>();
        if (tokenEntry.Fault == FacebookFault.MeBlankId)
        {
            payload["id"] = "   ";
        }
        else if (tokenEntry.Fault == FacebookFault.MeMissingIdWithForgedSub)
        {
            payload["sub"] = "forged-fb-sub";
        }
        else if (tokenEntry.Fault != FacebookFault.MeMissingId)
        {
            payload["id"] = tokenEntry.User.Id;
        }

        var requestedFields = (this.LastMeFields ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (requestedFields.Contains("name", StringComparer.Ordinal) && tokenEntry.User.Name is not null)
        {
            payload["name"] = tokenEntry.User.Name;
        }

        if (requestedFields.Contains("email", StringComparer.Ordinal) && tokenEntry.User.Email is not null)
        {
            payload["email"] = tokenEntry.User.Email;
        }

        if (tokenEntry.User.EmailVerified is bool emailVerified)
        {
            payload["email_verified"] = emailVerified;
        }

        return Json(payload);
    }

    public static string ComputeAppSecretProof(string clientSecret, string accessToken)
    {
        var key = Encoding.UTF8.GetBytes(clientSecret);
        var message = Encoding.UTF8.GetBytes(accessToken);
        return Convert.ToHexStringLower(HMACSHA256.HashData(key, message));
    }

    private static HttpResponseMessage Json(object body, HttpStatusCode status = HttpStatusCode.OK) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private sealed record PendingCode(string RedirectUri, FakeFacebookUser User, FacebookFault Fault);

    private sealed record TokenEntry(FakeFacebookUser User, FacebookFault Fault);
}

public sealed record FakeFacebookUser(string Id, string? Email, string? Name, bool? EmailVerified = null);

public enum FacebookFault
{
    None,
    TokenEndpointError,
    MeOAuthException,
    MeInvalidAppSecretProof,
    MeMissingId,
    MeMissingIdWithForgedSub,
    MeBlankId,
}
