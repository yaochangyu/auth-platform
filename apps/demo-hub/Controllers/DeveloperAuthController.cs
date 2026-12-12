using System.Net.Http.Headers;
using System.Text.Json;
using DemoHub.Infrastructure;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.Options;

namespace DemoHub.Controllers;

public sealed class DeveloperAuthController(
    OAuthFlowStore store,
    IHttpClientFactory httpClientFactory,
    IOptions<DemoHubOptions> options,
    TimeProvider timeProvider) : ControllerBase
{
    public const string DevCookieName = "demo_hub_dev";

    private readonly DemoHubOptions _cfg = options.Value;

    [HttpGet("/auth/developer/login")]
    public IActionResult Login()
    {
        var verifier = PkceHelper.GenerateRandom();
        var challenge = PkceHelper.ComputeChallenge(verifier);
        var state = PkceHelper.GenerateRandom(16);
        var redirectUri = $"{this._cfg.PublicBaseUrl.TrimEnd('/')}/auth/developer/callback";
        var scope = "openid profile email developer_api";

        var authorizeUrl = QueryHelpers.AddQueryString(
            $"{this._cfg.AuthPublicBaseUrl.TrimEnd('/')}/connect/authorize",
            new Dictionary<string, string?>
            {
                ["client_id"] = this._cfg.DevHubClientId,
                ["response_type"] = "code",
                ["redirect_uri"] = redirectUri,
                ["scope"] = scope,
                ["state"] = state,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
            });

        store.SavePending(new PendingFlow(
            state,
            "dev",
            "dev",
            verifier,
            challenge,
            redirectUri,
            scope,
            authorizeUrl,
            timeProvider.GetUtcNow()));

        return this.Redirect(authorizeUrl);
    }

    [HttpGet("/auth/developer/callback")]
    public async Task<IActionResult> Callback(
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        CancellationToken cancellationToken)
    {
        if (!string.IsNullOrEmpty(error))
        {
            return this.Redirect($"/?dev_error={Uri.EscapeDataString(errorDescription ?? error)}");
        }

        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
        {
            return this.Redirect("/?dev_error=" + Uri.EscapeDataString("開發者回呼缺少授權碼或 state。"));
        }

        var flow = store.TakePending(state, "dev");
        if (flow is null)
        {
            return this.Redirect("/?dev_error=" + Uri.EscapeDataString("開發者授權 state 無效或已逾時。"));
        }

        var client = httpClientFactory.CreateClient();
        var authInternal = this._cfg.AuthInternalBaseUrl.TrimEnd('/');

        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = this._cfg.DevHubClientId,
            ["redirect_uri"] = flow.RedirectUri,
            ["code_verifier"] = flow.CodeVerifier,
        });

        using var tokenResponse = await client.PostAsync($"{authInternal}/connect/token", tokenForm, cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode)
        {
            return this.Redirect("/?dev_error=" + Uri.EscapeDataString("開發者換發存取權杖失敗。"));
        }

        var tokenJson = await tokenResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var accessToken = tokenJson.GetProperty("access_token").GetString()!;
        var expiresIn = tokenJson.TryGetProperty("expires_in", out var expEl) ? expEl.GetInt32() : 900;

        string? email = null;
        string? sub = null;
        string? nickname = null;

        using var userInfoRequest = new HttpRequestMessage(HttpMethod.Get, $"{authInternal}/connect/userinfo");
        userInfoRequest.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var userInfoResponse = await client.SendAsync(userInfoRequest, cancellationToken);
        if (userInfoResponse.IsSuccessStatusCode)
        {
            var userInfo = await userInfoResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
            if (userInfo.TryGetProperty("email", out var emailEl))
            {
                email = emailEl.GetString();
            }
            if (userInfo.TryGetProperty("sub", out var subEl))
            {
                sub = subEl.GetString();
            }
            if (userInfo.TryGetProperty("nickname", out var nickEl))
            {
                nickname = nickEl.GetString();
            }
        }

        var session = store.SaveDevSession(new DevSessionState
        {
            SessionId = PkceHelper.GenerateRandom(24),
            AccessToken = accessToken,
            Email = email,
            Sub = sub,
            Nickname = nickname,
            ExpiresAt = timeProvider.GetUtcNow().AddSeconds(expiresIn),
        });

        this.Response.Cookies.Append(DevCookieName, session.SessionId, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true,
        });

        return this.Redirect("/");
    }

    [HttpPost("/api/demo/developer/logout")]
    public IActionResult Logout()
    {
        store.RemoveDevSession(this.Request.Cookies[DevCookieName]);
        this.Response.Cookies.Delete(DevCookieName, new CookieOptions { Path = "/" });
        return this.NoContent();
    }
}
