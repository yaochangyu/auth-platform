using System.Net.Http.Headers;
using System.Text.Json;
using DemoHub.Contracts;
using DemoHub.Entities;
using DemoHub.Infrastructure;
using DemoHub.Validators;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DemoHub.Controllers;

public sealed class SiteAuthController(
    DemoHubDbContext db,
    SecretProtector protector,
    OAuthFlowStore store,
    IHttpClientFactory httpClientFactory,
    IOptions<DemoHubOptions> options,
    TimeProvider timeProvider) : ControllerBase
{
    private readonly DemoHubOptions _cfg = options.Value;

    public static string CookieNameFor(string slug) => $"demo_site_{slug}";

    [HttpGet("/sites/{slug}/login")]
    public async Task<IActionResult> Login(string slug, [FromQuery] string? scopes, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound($"找不到 Demo 站台：{slug}");
        }

        if (string.IsNullOrEmpty(site.ProtectedClientSecret))
        {
            var session = store.GetOrCreateSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
            this.AppendSiteCookie(slug, session.SessionId);
            session.LastError = "此站台尚未完成管理員審核或尚未發行 Client Secret，無法進行 SSO 登入。";
            return this.Redirect($"/sites/{slug}");
        }

        var requestedList = string.IsNullOrWhiteSpace(scopes)
            ? site.DefaultScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries)
            : scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var normalized = DemoScopeRules.Normalize(
            requestedList.Where(s => DemoScopeRules.AllowedScopes.Contains(s, StringComparer.Ordinal)).ToArray());
        var scopeText = string.Join(' ', normalized);

        var verifier = PkceHelper.GenerateRandom();
        var challenge = PkceHelper.ComputeChallenge(verifier);
        var state = PkceHelper.GenerateRandom(16);
        var redirectUri = $"{this._cfg.PublicBaseUrl.TrimEnd('/')}/sites/{slug}/callback";

        var authorizeUrl = QueryHelpers.AddQueryString(
            $"{this._cfg.AuthPublicBaseUrl.TrimEnd('/')}/connect/authorize",
            new Dictionary<string, string?>
            {
                ["client_id"] = site.ClientId,
                ["response_type"] = "code",
                ["redirect_uri"] = redirectUri,
                ["scope"] = scopeText,
                ["state"] = state,
                ["code_challenge"] = challenge,
                ["code_challenge_method"] = "S256",
            });

        store.SavePending(new PendingFlow(
            state,
            "site",
            slug,
            verifier,
            challenge,
            redirectUri,
            scopeText,
            authorizeUrl,
            timeProvider.GetUtcNow()));

        return this.Redirect(authorizeUrl);
    }

    [HttpGet("/sites/{slug}/callback")]
    public async Task<IActionResult> Callback(
        string slug,
        [FromQuery] string? code,
        [FromQuery] string? state,
        [FromQuery] string? error,
        [FromQuery(Name = "error_description")] string? errorDescription,
        CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound($"找不到 Demo 站台：{slug}");
        }

        var session = store.GetOrCreateSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
        this.AppendSiteCookie(slug, session.SessionId);

        if (!string.IsNullOrEmpty(error))
        {
            session.LastError = string.IsNullOrWhiteSpace(errorDescription) ? error : $"{error}：{errorDescription}";
            session.Trace.Add(new OAuthTraceStep(
                "授權遭拒或失敗（Callback）",
                "GET",
                $"/sites/{slug}/callback",
                null,
                timeProvider.GetUtcNow(),
                new { error, errorDescription, state }));
            return this.Redirect($"/sites/{slug}");
        }

        if (string.IsNullOrEmpty(code) || string.IsNullOrEmpty(state))
        {
            session.LastError = "回呼缺少授權碼或 state。";
            return this.Redirect($"/sites/{slug}");
        }

        var flow = store.TakePending(state, "site", slug);
        if (flow is null)
        {
            session.LastError = "state 驗證失敗或授權已逾時（超過 10 分鐘）。";
            return this.Redirect($"/sites/{slug}");
        }

        session.LastError = null;
        session.LastCodeVerifier = flow.CodeVerifier;
        session.LastCodeChallenge = flow.CodeChallenge;
        session.LastAuthorizeUrl = flow.AuthorizeUrl;
        session.Trace.Clear();

        session.Trace.Add(new OAuthTraceStep(
            "1. 發起授權請求 (PKCE S256)",
            "GET (302)",
            $"{this._cfg.AuthPublicBaseUrl.TrimEnd('/')}/connect/authorize",
            302,
            flow.CreatedAt,
            new
            {
                clientId = site.ClientId,
                redirectUri = flow.RedirectUri,
                scope = flow.RequestedScopes,
                state = flow.State,
                codeChallenge = flow.CodeChallenge,
                codeChallengeMethod = "S256",
            }));

        session.Trace.Add(new OAuthTraceStep(
            "2. 會員完成登入與同意，收回 Authorization Code",
            "GET (Callback)",
            $"/sites/{slug}/callback",
            200,
            timeProvider.GetUtcNow(),
            new
            {
                codePreview = MaskPreview(code),
                state,
            }));

        string clientSecret;
        try
        {
            clientSecret = protector.Unprotect(site.ProtectedClientSecret);
        }
        catch
        {
            session.LastError = "無法解密站台 Client Secret，請於主控台重新設定金鑰。";
            return this.Redirect($"/sites/{slug}");
        }

        var client = httpClientFactory.CreateClient();
        var authInternal = this._cfg.AuthInternalBaseUrl.TrimEnd('/');

        using var tokenForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code",
            ["code"] = code,
            ["client_id"] = site.ClientId,
            ["client_secret"] = clientSecret,
            ["redirect_uri"] = flow.RedirectUri,
            ["code_verifier"] = flow.CodeVerifier,
        });

        using var tokenResponse = await client.PostAsync($"{authInternal}/connect/token", tokenForm, cancellationToken);
        var tokenRaw = await tokenResponse.Content.ReadAsStringAsync(cancellationToken);
        if (!tokenResponse.IsSuccessStatusCode)
        {
            session.LastError = $"換發 Token 失敗（HTTP {(int)tokenResponse.StatusCode}）：{tokenRaw}";
            session.Trace.Add(new OAuthTraceStep(
                "3. 後端換發 Token 失敗",
                "POST",
                "/connect/token",
                (int)tokenResponse.StatusCode,
                timeProvider.GetUtcNow(),
                TryParseJson(tokenRaw)));

            // invalid_grant：授權已失效，本站先前的登入一併結束；保留 Session 以顯示原因。
            if (IsInvalidGrant(tokenRaw))
            {
                session.AccessToken = session.IdToken = session.RefreshToken = null;
                session.UserInfo = null;
            }

            return this.Redirect($"/sites/{slug}");
        }

        var tokenJson = JsonDocument.Parse(tokenRaw).RootElement;
        session.AccessToken = tokenJson.GetProperty("access_token").GetString();
        session.IdToken = tokenJson.TryGetProperty("id_token", out var idEl) ? idEl.GetString() : null;
        session.RefreshToken = tokenJson.TryGetProperty("refresh_token", out var rtEl) ? rtEl.GetString() : null;
        session.TokenType = tokenJson.TryGetProperty("token_type", out var ttEl) ? ttEl.GetString() : "Bearer";
        session.Scope = tokenJson.TryGetProperty("scope", out var scEl) ? scEl.GetString() : flow.RequestedScopes;
        session.ExpiresIn = tokenJson.TryGetProperty("expires_in", out var expEl) ? expEl.GetInt32() : 900;
        session.ExpiresAt = timeProvider.GetUtcNow().AddSeconds(session.ExpiresIn ?? 900);

        session.Trace.Add(new OAuthTraceStep(
            "3. 後端以 code + client_secret + code_verifier 換取 Token",
            "POST",
            "/connect/token",
            (int)tokenResponse.StatusCode,
            timeProvider.GetUtcNow(),
            new
            {
                tokenType = session.TokenType,
                scope = session.Scope,
                expiresIn = session.ExpiresIn,
                hasIdToken = session.IdToken is not null,
                hasRefreshToken = session.RefreshToken is not null,
            }));

        await this.FetchAndRecordUserInfoAsync(client, session, "4. 攜帶 Access Token 取得會員資料", cancellationToken);

        return this.Redirect($"/sites/{slug}");
    }

    [HttpGet("/api/demo/sites/{slug}/session")]
    public async Task<ActionResult<SiteSessionResponse>> GetSession(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        var session = store.GetSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
        return this.Ok(this.BuildSessionResponse(site, session));
    }

    [HttpPost("/api/demo/sites/{slug}/userinfo")]
    public async Task<ActionResult<SiteSessionResponse>> RefreshUserInfo(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        var session = store.GetSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
        if (session?.AccessToken is null)
        {
            return this.BadRequest(new ProblemDetails { Title = "此站台尚未取得 Access Token。" });
        }

        var client = httpClientFactory.CreateClient();
        await this.FetchAndRecordUserInfoAsync(client, session, "手動重驗：呼叫 /connect/userinfo", cancellationToken);

        return this.Ok(this.BuildSessionResponse(site, session));
    }

    [HttpPost("/api/demo/sites/{slug}/refresh")]
    public async Task<ActionResult<SiteSessionResponse>> RefreshTokens(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        var session = store.GetSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
        if (session?.RefreshToken is null)
        {
            return this.BadRequest(new ProblemDetails { Title = "此站台目前沒有 Refresh Token（請確認授權時有勾選 offline_access）。" });
        }

        var clientSecret = protector.Unprotect(site.ProtectedClientSecret);
        var client = httpClientFactory.CreateClient();
        var authInternal = this._cfg.AuthInternalBaseUrl.TrimEnd('/');

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "refresh_token",
            ["refresh_token"] = session.RefreshToken,
            ["client_id"] = site.ClientId,
            ["client_secret"] = clientSecret,
        });

        using var response = await client.PostAsync($"{authInternal}/connect/token", form, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);

        if (!response.IsSuccessStatusCode)
        {
            session.LastError = $"Refresh Token 續期失敗（HTTP {(int)response.StatusCode}）：{raw}";
            session.Trace.Add(new OAuthTraceStep(
                "Refresh Token 續期失敗（輪替被拒或授權已撤銷）",
                "POST",
                "/connect/token (refresh_token)",
                (int)response.StatusCode,
                timeProvider.GetUtcNow(),
                TryParseJson(raw)));

            // invalid_grant：授權已失效（會員登出、切換帳號或登入過期），本站的登入一併結束。
            if (IsInvalidGrant(raw))
            {
                store.RemoveSiteSession(this.Request.Cookies[CookieNameFor(slug)]);
                this.Response.Cookies.Delete(CookieNameFor(slug), new CookieOptions { Path = "/" });
                return this.Ok(this.BuildSessionResponse(site, null) with
                {
                    LastError = "授權已失效（invalid_grant）：你可能已在會員中心登出、切換帳號或登入已過期，請重新登入。",
                    Trace = session.Trace,
                });
            }

            return this.Ok(this.BuildSessionResponse(site, session));
        }

        var json = JsonDocument.Parse(raw).RootElement;
        session.LastError = null;
        session.AccessToken = json.GetProperty("access_token").GetString();
        if (json.TryGetProperty("id_token", out var idEl))
        {
            session.IdToken = idEl.GetString();
        }
        if (json.TryGetProperty("refresh_token", out var rtEl))
        {
            session.RefreshToken = rtEl.GetString();
        }
        session.ExpiresIn = json.TryGetProperty("expires_in", out var expEl) ? expEl.GetInt32() : 900;
        session.ExpiresAt = timeProvider.GetUtcNow().AddSeconds(session.ExpiresIn ?? 900);

        session.Trace.Add(new OAuthTraceStep(
            "使用 Refresh Token 換發新權杖（RTR 輪替）",
            "POST",
            "/connect/token (refresh_token)",
            (int)response.StatusCode,
            timeProvider.GetUtcNow(),
            new
            {
                expiresIn = session.ExpiresIn,
                rotatedRefreshToken = json.TryGetProperty("refresh_token", out _),
            }));

        return this.Ok(this.BuildSessionResponse(site, session));
    }

    [HttpPost("/api/demo/sites/{slug}/revoke")]
    public async Task<ActionResult<SiteSessionResponse>> RevokeToken(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        var session = store.GetSiteSession(this.Request.Cookies[CookieNameFor(slug)], slug);
        if (session is null || (session.RefreshToken is null && session.AccessToken is null))
        {
            return this.BadRequest(new ProblemDetails { Title = "此站台目前沒有可撤銷的權杖。" });
        }

        var tokenToRevoke = session.RefreshToken ?? session.AccessToken!;
        var hint = session.RefreshToken is not null ? "refresh_token" : "access_token";
        var clientSecret = protector.Unprotect(site.ProtectedClientSecret);
        var client = httpClientFactory.CreateClient();
        var authInternal = this._cfg.AuthInternalBaseUrl.TrimEnd('/');

        using var form = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["token"] = tokenToRevoke,
            ["token_type_hint"] = hint,
            ["client_id"] = site.ClientId,
            ["client_secret"] = clientSecret,
        });

        using var response = await client.PostAsync($"{authInternal}/connect/revocation", form, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);

        session.Trace.Add(new OAuthTraceStep(
            $"撤銷 {hint} (RFC 7009)",
            "POST",
            "/connect/revocation",
            (int)response.StatusCode,
            timeProvider.GetUtcNow(),
            string.IsNullOrWhiteSpace(raw) ? new { revoked = hint } : TryParseJson(raw)));

        return this.Ok(this.BuildSessionResponse(site, session));
    }

    [HttpPost("/api/demo/sites/{slug}/logout")]
    public IActionResult Logout(string slug)
    {
        store.RemoveSiteSession(this.Request.Cookies[CookieNameFor(slug)]);
        this.Response.Cookies.Delete(CookieNameFor(slug), new CookieOptions { Path = "/" });
        return this.NoContent();
    }

    private async Task FetchAndRecordUserInfoAsync(
        HttpClient client,
        SiteSessionState session,
        string stepTitle,
        CancellationToken cancellationToken)
    {
        var authInternal = this._cfg.AuthInternalBaseUrl.TrimEnd('/');
        using var request = new HttpRequestMessage(HttpMethod.Get, $"{authInternal}/connect/userinfo");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", session.AccessToken);

        using var response = await client.SendAsync(request, cancellationToken);
        var raw = await response.Content.ReadAsStringAsync(cancellationToken);
        var parsed = TryParseJson(raw);

        if (response.IsSuccessStatusCode)
        {
            session.LastError = null;
            session.UserInfo = parsed;
        }
        else
        {
            session.LastError = $"呼叫 /connect/userinfo 失敗（HTTP {(int)response.StatusCode}）";
        }

        session.Trace.Add(new OAuthTraceStep(
            stepTitle,
            "GET",
            "/connect/userinfo",
            (int)response.StatusCode,
            timeProvider.GetUtcNow(),
            parsed));
    }

    private SiteSessionResponse BuildSessionResponse(DemoSite site, SiteSessionState? session)
    {
        var dto = new DemoSiteDto(
            site.Id,
            site.Slug,
            site.Name,
            site.Description,
            site.AccentColor,
            site.ClientId,
            !string.IsNullOrEmpty(site.ProtectedClientSecret),
            site.DeveloperApplicationId,
            $"{this._cfg.PublicBaseUrl.TrimEnd('/')}/sites/{site.Slug}/callback",
            site.DefaultScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            site.IsSeeded,
            site.CreatedAt,
            site.UpdatedAt);

        if (session is null)
        {
            return new SiteSessionResponse(dto, false, null, null, null, null, null, null, []);
        }

        SiteTokenSnapshot? snapshot = session.AccessToken is null
            ? null
            : new SiteTokenSnapshot(
                session.TokenType,
                session.Scope,
                session.ExpiresIn,
                session.ExpiresAt,
                session.RefreshToken is not null,
                MaskPreview(session.AccessToken),
                PkceHelper.DecodeJwt(session.AccessToken),
                PkceHelper.DecodeJwt(session.IdToken));

        return new SiteSessionResponse(
            dto,
            session.AccessToken is not null,
            session.LastError,
            snapshot,
            session.UserInfo,
            session.LastCodeVerifier,
            session.LastCodeChallenge,
            session.LastAuthorizeUrl,
            session.Trace);
    }

    private void AppendSiteCookie(string slug, string sessionId) =>
        this.Response.Cookies.Append(CookieNameFor(slug), sessionId, new CookieOptions
        {
            HttpOnly = true,
            SameSite = SameSiteMode.Lax,
            Path = "/",
            IsEssential = true,
        });

    private static string MaskPreview(string token) =>
        token.Length <= 24 ? token : $"{token[..12]}...{token[^8..]}";

    private static bool IsInvalidGrant(string raw) =>
        TryParseJson(raw).TryGetProperty("error", out var error) && error.GetString() == "invalid_grant";

    private static JsonElement TryParseJson(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return JsonDocument.Parse("{}").RootElement.Clone();
        }

        try
        {
            return JsonDocument.Parse(raw).RootElement.Clone();
        }
        catch
        {
            return JsonSerializer.SerializeToElement(new { raw });
        }
    }
}
