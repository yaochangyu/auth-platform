using System.Net.Http.Headers;
using System.Text.Json;
using DemoHub.Contracts;
using DemoHub.Entities;
using DemoHub.Infrastructure;
using DemoHub.Validators;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;

namespace DemoHub.Controllers;

[ApiController]
[Route("api/demo")]
public sealed class DemoSitesController(
    DemoHubDbContext db,
    SecretProtector protector,
    OAuthFlowStore store,
    IHttpClientFactory httpClientFactory,
    IOptions<DemoHubOptions> options,
    IValidator<CreateDemoSiteRequest> createValidator,
    IValidator<UpdateDemoSiteRequest> updateValidator,
    IValidator<ProvisionDemoSiteRequest> provisionValidator,
    TimeProvider timeProvider) : ControllerBase
{
    private readonly DemoHubOptions _cfg = options.Value;

    [HttpGet("config")]
    public ActionResult<DemoHubConfigResponse> GetConfig()
    {
        var devSessionId = this.Request.Cookies[DeveloperAuthController.DevCookieName];
        var dev = store.GetDevSession(devSessionId);
        var publicBase = this._cfg.PublicBaseUrl.TrimEnd('/');

        return this.Ok(new DemoHubConfigResponse(
            publicBase,
            this._cfg.AuthPublicBaseUrl.TrimEnd('/'),
            this._cfg.MemberWebPublicBaseUrl.TrimEnd('/'),
            this._cfg.DeveloperWebPublicBaseUrl.TrimEnd('/'),
            this._cfg.AdminWebPublicBaseUrl.TrimEnd('/'),
            this._cfg.MailpitPublicUrl.TrimEnd('/'),
            this._cfg.SmspitPublicUrl.TrimEnd('/'),
            this._cfg.DevHubClientId,
            $"{publicBase}/auth/developer/callback",
            dev is null
                ? new DeveloperLinkStatus(false, null, null, null, null)
                : new DeveloperLinkStatus(true, dev.Email, dev.Nickname, dev.Sub, dev.ExpiresAt)));
    }

    [HttpGet("sites")]
    public async Task<ActionResult<IReadOnlyList<DemoSiteDto>>> ListSites(CancellationToken cancellationToken)
    {
        var sites = await db.DemoSites
            .OrderBy(site => site.CreatedAt)
            .ToListAsync(cancellationToken);

        return this.Ok(sites.Select(this.ToDto).ToList());
    }

    [HttpGet("sites/{slug}")]
    public async Task<ActionResult<DemoSiteDto>> GetSite(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        return site is null ? this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" }) : this.Ok(this.ToDto(site));
    }

    [HttpPost("sites")]
    public async Task<ActionResult<DemoSiteDto>> CreateSite(CreateDemoSiteRequest request, CancellationToken cancellationToken)
    {
        var validation = await createValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        var slug = request.Slug.Trim().ToLowerInvariant();
        if (await db.DemoSites.AnyAsync(site => site.Slug == slug, cancellationToken))
        {
            return this.Conflict(new ProblemDetails { Title = $"站台代碼 {slug} 已存在。" });
        }

        var now = timeProvider.GetUtcNow();
        var scopes = DemoScopeRules.Normalize(request.DefaultScopes);
        var site = new DemoSite
        {
            Id = Guid.NewGuid(),
            Slug = slug,
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            AccentColor = NormalizeColor(request.AccentColor),
            ClientId = request.ClientId.Trim(),
            ProtectedClientSecret = protector.Protect(request.ClientSecret.Trim()),
            DefaultScopes = string.Join(' ', scopes),
            IsSeeded = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.DemoSites.Add(site);
        await db.SaveChangesAsync(cancellationToken);

        return this.CreatedAtAction(nameof(this.GetSite), new { slug = site.Slug }, this.ToDto(site));
    }

    [HttpPut("sites/{slug}")]
    public async Task<ActionResult<DemoSiteDto>> UpdateSite(string slug, UpdateDemoSiteRequest request, CancellationToken cancellationToken)
    {
        var validation = await updateValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        site.Name = request.Name.Trim();
        site.Description = request.Description.Trim();
        site.AccentColor = NormalizeColor(request.AccentColor);
        site.ClientId = request.ClientId.Trim();
        if (!string.IsNullOrWhiteSpace(request.ClientSecret))
        {
            site.ProtectedClientSecret = protector.Protect(request.ClientSecret.Trim());
        }

        site.DefaultScopes = string.Join(' ', DemoScopeRules.Normalize(request.DefaultScopes));
        site.UpdatedAt = timeProvider.GetUtcNow();

        await db.SaveChangesAsync(cancellationToken);
        return this.Ok(this.ToDto(site));
    }

    [HttpDelete("sites/{slug}")]
    public async Task<IActionResult> DeleteSite(string slug, CancellationToken cancellationToken)
    {
        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        db.DemoSites.Remove(site);
        await db.SaveChangesAsync(cancellationToken);
        store.RemoveSessionsForSlug(slug);
        this.Response.Cookies.Delete(SiteAuthController.CookieNameFor(slug), new CookieOptions { Path = "/" });

        return this.NoContent();
    }

    [HttpPost("sites/provision")]
    public async Task<ActionResult<DemoSiteDto>> ProvisionSite(ProvisionDemoSiteRequest request, CancellationToken cancellationToken)
    {
        var dev = store.GetDevSession(this.Request.Cookies[DeveloperAuthController.DevCookieName]);
        if (dev is null)
        {
            return this.Unauthorized(new ProblemDetails { Title = "請先連結開發者帳號後再一鍵申請。" });
        }

        var validation = await provisionValidator.ValidateAsync(request, cancellationToken);
        if (!validation.IsValid)
        {
            return this.ValidationProblem(new ValidationProblemDetails(validation.ToDictionary()));
        }

        var slug = request.Slug.Trim().ToLowerInvariant();
        if (await db.DemoSites.AnyAsync(site => site.Slug == slug, cancellationToken))
        {
            return this.Conflict(new ProblemDetails { Title = $"站台代碼 {slug} 已存在。" });
        }

        var publicBase = this._cfg.PublicBaseUrl.TrimEnd('/');
        var redirectUri = $"{publicBase}/sites/{slug}/callback";
        var scopes = DemoScopeRules.Normalize(request.DefaultScopes);
        var devApiBase = this._cfg.DeveloperApiBaseUrl.TrimEnd('/');

        var client = httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", dev.AccessToken);

        // 1. 建立應用專案
        var appPayload = new
        {
            name = request.Name.Trim(),
            description = string.IsNullOrWhiteSpace(request.Description)
                ? $"Demo Hub 站台 ({slug})"
                : request.Description.Trim(),
            contactEmail = dev.Email ?? "demo@example.com",
            logoUrl = (string?)null,
            homepageUrl = $"{publicBase}/sites/{slug}",
        };
        using var createAppResponse = await client.PostAsJsonAsync($"{devApiBase}/api/v1/applications", appPayload, cancellationToken);
        if (!createAppResponse.IsSuccessStatusCode)
        {
            var errBody = await createAppResponse.Content.ReadAsStringAsync(cancellationToken);
            return this.StatusCode((int)createAppResponse.StatusCode, new ProblemDetails
            {
                Title = "向 developer-api 建立應用專案失敗。",
                Detail = errBody,
            });
        }

        var appJson = await createAppResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var applicationId = appJson.GetProperty("id").GetString()!;
        var clientId = appJson.GetProperty("clientId").GetString()!;

        // 2. 配置 OAuth 2.1 Confidential Client 設定
        var oauthPayload = new
        {
            clientType = "Confidential",
            redirectUris = new[] { redirectUri },
            postLogoutRedirectUris = Array.Empty<string>(),
            scopes,
        };
        using var putOAuthResponse = await client.PutAsJsonAsync(
            $"{devApiBase}/api/v1/applications/{applicationId}/oauth-client",
            oauthPayload,
            cancellationToken);
        if (!putOAuthResponse.IsSuccessStatusCode)
        {
            var errBody = await putOAuthResponse.Content.ReadAsStringAsync(cancellationToken);
            return this.StatusCode((int)putOAuthResponse.StatusCode, new ProblemDetails
            {
                Title = "設定 OAuth 2.1 客戶端參數失敗。",
                Detail = errBody,
            });
        }

        // 3. 發行 Client Secret
        using var secretResponse = await client.PostAsync(
            $"{devApiBase}/api/v1/applications/{applicationId}/oauth-client/secrets",
            content: null,
            cancellationToken);
        if (!secretResponse.IsSuccessStatusCode)
        {
            var errBody = await secretResponse.Content.ReadAsStringAsync(cancellationToken);
            return this.StatusCode((int)secretResponse.StatusCode, new ProblemDetails
            {
                Title = "發行 Client Secret 失敗。",
                Detail = errBody,
            });
        }

        var secretJson = await secretResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var plaintextSecret = secretJson.GetProperty("secret").GetString()!;

        var now = timeProvider.GetUtcNow();
        var site = new DemoSite
        {
            Id = Guid.NewGuid(),
            Slug = slug,
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            AccentColor = NormalizeColor(request.AccentColor),
            ClientId = clientId,
            ProtectedClientSecret = protector.Protect(plaintextSecret),
            DefaultScopes = string.Join(' ', scopes),
            IsSeeded = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        db.DemoSites.Add(site);
        await db.SaveChangesAsync(cancellationToken);

        return this.CreatedAtAction(nameof(this.GetSite), new { slug = site.Slug }, this.ToDto(site));
    }

    internal DemoSiteDto ToDto(DemoSite site) =>
        new(
            site.Id,
            site.Slug,
            site.Name,
            site.Description,
            site.AccentColor,
            site.ClientId,
            !string.IsNullOrEmpty(site.ProtectedClientSecret),
            $"{this._cfg.PublicBaseUrl.TrimEnd('/')}/sites/{site.Slug}/callback",
            site.DefaultScopes.Split(' ', StringSplitOptions.RemoveEmptyEntries),
            site.IsSeeded,
            site.CreatedAt,
            site.UpdatedAt);

    private static string NormalizeColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return "#0f766e";
        }

        var trimmed = color.Trim();
        return trimmed.StartsWith('#') && (trimmed.Length == 7 || trimmed.Length == 4)
            ? trimmed
            : "#0f766e";
    }
}
