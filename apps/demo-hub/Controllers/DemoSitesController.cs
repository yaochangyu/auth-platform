using System.Net.Http.Headers;
using System.Text.Json;
using DemoHub.Contracts;
using DemoHub.Entities;
using DemoHub.Infrastructure;
using DemoHub.Validators;
using FluentValidation;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;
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

        var conflict = await this.TrySaveNewSiteAsync(site, cancellationToken);
        if (conflict is not null)
        {
            return conflict;
        }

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

        // 送出單一申請單至 developer-api，狀態預設為 PendingReview（需經管理員審核後才可發行 Secret）
        var appPayload = new
        {
            name = request.Name.Trim(),
            description = string.IsNullOrWhiteSpace(request.Description)
                ? $"Demo Hub 站台 ({slug})"
                : request.Description.Trim(),
            contactEmail = dev.Email ?? "demo@example.com",
            logoUrl = (string?)null,
            homepageUrl = $"{publicBase}/sites/{slug}",
            purpose = request.Purpose.Trim(),
            organizationName = string.IsNullOrWhiteSpace(request.OrganizationName) ? null : request.OrganizationName.Trim(),
            oauthClient = new
            {
                clientType = "Confidential",
                redirectUris = new[] { redirectUri },
                postLogoutRedirectUris = Array.Empty<string>(),
                scopes,
            },
        };
        using var createAppResponse = await client.PostAsJsonAsync($"{devApiBase}/api/v1/applications", appPayload, cancellationToken);
        if (!createAppResponse.IsSuccessStatusCode)
        {
            var errBody = await createAppResponse.Content.ReadAsStringAsync(cancellationToken);
            return this.StatusCode((int)createAppResponse.StatusCode, new ProblemDetails
            {
                Title = "向 developer-api 送出申請單失敗。",
                Detail = errBody,
            });
        }

        // 已知限制：併發送出相同代稱時，撞鍵落敗者的申請單會留在 PendingReview（developer-api 沒有刪除端點）。
        // 示範工具可接受；重試會被上面的代稱檢查擋下，不會累積。
        var appJson = await createAppResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var applicationId = appJson.GetProperty("id").GetGuid();
        var clientId = appJson.GetProperty("clientId").GetString()!;

        var now = timeProvider.GetUtcNow();
        var site = new DemoSite
        {
            Id = Guid.NewGuid(),
            Slug = slug,
            Name = request.Name.Trim(),
            Description = request.Description.Trim(),
            AccentColor = NormalizeColor(request.AccentColor),
            ClientId = clientId,
            ProtectedClientSecret = string.Empty,
            DeveloperApplicationId = applicationId,
            DefaultScopes = string.Join(' ', scopes),
            IsSeeded = false,
            CreatedAt = now,
            UpdatedAt = now,
        };

        var conflict = await this.TrySaveNewSiteAsync(site, cancellationToken);
        if (conflict is not null)
        {
            return conflict;
        }

        return this.CreatedAtAction(nameof(this.GetSite), new { slug = site.Slug }, this.ToDto(site));
    }

    private async Task<ActionResult?> TrySaveNewSiteAsync(DemoSite site, CancellationToken cancellationToken)
    {
        db.DemoSites.Add(site);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return null;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation, ConstraintName: DemoHubDbContext.SlugIndexName })
        {
            return this.Conflict(new ProblemDetails { Title = $"站台代碼 {site.Slug} 已存在。" });
        }
    }

    [HttpGet("sites/{slug}/application-status")]
    public async Task<ActionResult<DeveloperApplicationStatusDto>> GetApplicationStatus(string slug, CancellationToken cancellationToken)
    {
        var dev = store.GetDevSession(this.Request.Cookies[DeveloperAuthController.DevCookieName]);
        if (dev is null)
        {
            return this.Unauthorized(new ProblemDetails { Title = "請先連結開發者帳號後再查詢審核狀態。" });
        }

        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        if (site.DeveloperApplicationId is null)
        {
            return this.BadRequest(new ProblemDetails { Title = "此站台未關聯平台申請單。" });
        }

        var client = httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", dev.AccessToken);
        var devApiBase = this._cfg.DeveloperApiBaseUrl.TrimEnd('/');

        using var response = await client.GetAsync(
            $"{devApiBase}/api/v1/applications/{site.DeveloperApplicationId}",
            cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            var errBody = await response.Content.ReadAsStringAsync(cancellationToken);
            return this.StatusCode((int)response.StatusCode, new ProblemDetails
            {
                Title = "查詢平台審核狀態失敗。",
                Detail = errBody,
            });
        }

        var appJson = await response.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var status = appJson.GetProperty("status").GetString() ?? "Unknown";
        var reviewComment = appJson.TryGetProperty("reviewComment", out var commentProp) && commentProp.ValueKind == JsonValueKind.String
            ? commentProp.GetString()
            : null;
        DateTimeOffset? reviewedAt = appJson.TryGetProperty("reviewedAt", out var reviewedProp) && reviewedProp.ValueKind == JsonValueKind.String
            && DateTimeOffset.TryParse(reviewedProp.GetString(), out var parsedDate)
            ? parsedDate
            : null;

        return this.Ok(new DeveloperApplicationStatusDto(status, reviewComment, reviewedAt));
    }

    [HttpPost("sites/{slug}/issue-secret")]
    public async Task<ActionResult<DemoSiteDto>> IssueSiteSecret(string slug, CancellationToken cancellationToken)
    {
        var dev = store.GetDevSession(this.Request.Cookies[DeveloperAuthController.DevCookieName]);
        if (dev is null)
        {
            return this.Unauthorized(new ProblemDetails { Title = "請先連結開發者帳號後再發行 Client Secret。" });
        }

        var site = await db.DemoSites.SingleOrDefaultAsync(entry => entry.Slug == slug, cancellationToken);
        if (site is null)
        {
            return this.NotFound(new ProblemDetails { Title = "找不到指定的 Demo 站台。" });
        }

        if (site.DeveloperApplicationId is null)
        {
            return this.BadRequest(new ProblemDetails { Title = "此站台未關聯平台申請單。" });
        }

        var client = httpClientFactory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", dev.AccessToken);
        var devApiBase = this._cfg.DeveloperApiBaseUrl.TrimEnd('/');

        using var secretResponse = await client.PostAsync(
            $"{devApiBase}/api/v1/applications/{site.DeveloperApplicationId}/oauth-client/secrets",
            content: null,
            cancellationToken);
        if (!secretResponse.IsSuccessStatusCode)
        {
            var errBody = await secretResponse.Content.ReadAsStringAsync(cancellationToken);
            var title = "發行 Client Secret 失敗。";
            try
            {
                var errJson = JsonSerializer.Deserialize<JsonElement>(errBody);
                if (errJson.TryGetProperty("title", out var titleProp) && titleProp.ValueKind == JsonValueKind.String)
                {
                    title = titleProp.GetString() ?? title;
                }
            }
            catch
            {
                // 保持預設訊息
            }

            return this.StatusCode((int)secretResponse.StatusCode, new ProblemDetails
            {
                Title = title,
                Detail = errBody,
            });
        }

        var secretJson = await secretResponse.Content.ReadFromJsonAsync<JsonElement>(cancellationToken);
        var plaintextSecret = secretJson.GetProperty("secret").GetString()!;

        site.ProtectedClientSecret = protector.Protect(plaintextSecret);
        site.UpdatedAt = timeProvider.GetUtcNow();
        await db.SaveChangesAsync(cancellationToken);

        return this.Ok(this.ToDto(site));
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
            site.DeveloperApplicationId,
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
