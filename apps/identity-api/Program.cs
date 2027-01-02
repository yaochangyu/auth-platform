using System.Text.Json.Serialization;
using AuthShared.Web;
using FluentValidation;
using IdentityApi.Contracts;
using IdentityApi.Domain;
using IdentityApi.Entities;
using IdentityApi.Handlers;
using IdentityApi.Infrastructure.GeoIp;
using IdentityApi.Health;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.Repositories;
using IdentityApi.Validators;
using IdentityApi.Workers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;
using Microsoft.IdentityModel.Protocols;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using IdentityApi.Email;
using IdentityApi.Sms;
using Microsoft.Extensions.Options;
using IdentityApi.OAuth;
using IdentityApi.Social;
using IdentityApi.Security;
using System.Security.Claims;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;
using OpenIddict.Abstractions;

var builder = WebApplication.CreateBuilder(args);

var permitLimit = builder.Configuration.GetValue("RateLimiting:PermitLimit", 5);
var loginPermitLimit = builder.Configuration.GetValue("RateLimiting:LoginPermitLimit", 15);
var windowSeconds = builder.Configuration.GetValue("RateLimiting:WindowSeconds", 60);
var segmentsPerWindow = builder.Configuration.GetValue("RateLimiting:SegmentsPerWindow", 6);

// 限流以解析後的客戶端 IP 分流：只有受信任反向代理（Auth:TrustedProxies / Auth:TrustedNetworks）轉送的 X-Forwarded-For
// 才會由 UseForwardedHeaders 套用到 Connection.RemoteIpAddress；這裡絕不直接讀轉送標頭（呼叫端可偽造）。
static string RateLimitPartitionKey(HttpContext httpContext) =>
    $"{httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown-client"}:{httpContext.Request.Path.Value?.ToLowerInvariant()}";

builder.Services.Configure<ForwardedHeadersOptions>(options =>
{
    options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
    foreach (var proxy in builder.Configuration.GetSection("Auth:TrustedProxies").Get<string[]>() ?? [])
    {
        options.KnownProxies.Add(System.Net.IPAddress.Parse(proxy));
    }

    // 容器編排中前端 nginx 的位址不固定，改以網段（CIDR）信任，例如 Docker 預設的 172.16.0.0/12。
    foreach (var network in builder.Configuration.GetSection("Auth:TrustedNetworks").Get<string[]>() ?? [])
    {
        options.KnownIPNetworks.Add(System.Net.IPNetwork.Parse(network));
    }
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
    options.OnRejected = async (context, cancellationToken) =>
    {
        var retryAfterSeconds = windowSeconds;
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
        {
            retryAfterSeconds = Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds));
        }

        context.HttpContext.Response.Headers.RetryAfter = retryAfterSeconds.ToString();
        var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails = new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/too-many-requests",
                Title = "請求頻率過高，請稍候再試",
                Status = StatusCodes.Status429TooManyRequests,
                Detail = $"請求頻率超出限制，請於 {retryAfterSeconds} 秒後重試。",
            },
        });
    };

    options.AddPolicy(RateLimitingPolicies.PublicAuth, httpContext =>
    {
        var partitionKey = RateLimitPartitionKey(httpContext);

        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = permitLimit,
            Window = TimeSpan.FromSeconds(windowSeconds),
            SegmentsPerWindow = segmentsPerWindow,
            QueueLimit = 0,
        });
    });

    options.AddPolicy(RateLimitingPolicies.Login, httpContext =>
    {
        var partitionKey = RateLimitPartitionKey(httpContext);

        return RateLimitPartition.GetSlidingWindowLimiter(partitionKey, _ => new SlidingWindowRateLimiterOptions
        {
            PermitLimit = loginPermitLimit,
            Window = TimeSpan.FromSeconds(windowSeconds),
            SegmentsPerWindow = segmentsPerWindow,
            QueueLimit = 0,
        });
    });
});

builder.Services.Configure<IdentityApi.Directories.LdapOptions>(builder.Configuration.GetSection(IdentityApi.Directories.LdapOptions.SectionName));
builder.Services.AddSingleton<IdentityApi.Directories.OpenLdapDirectoryService>();
builder.Services.AddSingleton<IdentityApi.Directories.IDirectoryAccounts>(sp => sp.GetRequiredService<IdentityApi.Directories.OpenLdapDirectoryService>());
builder.Services.AddScoped<IdentityApi.Directories.ICredentialVerifier, IdentityApi.Directories.CompositeCredentialVerifier>();
builder.Services.AddScoped<IdentityApi.Security.LoginGuard>();
builder.Services.AddScoped<IdentityApi.Security.PasswordReentryGuard>();
builder.Services.AddScoped<IdentityApi.Security.LdapMirrorSync>();
builder.Services.AddScoped<IdentityApi.Handlers.EmployeeEmailVerificationHandler>();
builder.Services.AddScoped<IdentityApi.Security.SecurityAudit>();
builder.Services.AddScoped<IdentityApi.Security.PasswordChanger>();
builder.Services.AddScoped<IdentityApi.Security.PasswordExpiryGuard>();
builder.Services.AddScoped<IdentityApi.Security.TwoFactorGuard>();
builder.Services.AddScoped<ExpiredPasswordHandler>();
builder.Services.AddScoped<IValidator<IdentityApi.Contracts.ExpiredPasswordRequest>, ExpiredPasswordRequestValidator>();
builder.Services.AddControllers(options =>
    {
        options.Filters.Add<IdentityApi.Security.LoginGuardFilter>();
        options.Filters.Add<IdentityApi.Security.TwoFactorRequiredFilter>();
    })
    .AddJsonOptions(options => options.JsonSerializerOptions.Converters.Add(new JsonStringEnumConverter()));
builder.Services.AddOpenApi();
builder.Services.AddPlatformProblemDetails();
builder.Services.PostConfigure<ProblemDetailsOptions>(options =>
{
    var previous = options.CustomizeProblemDetails;
    options.CustomizeProblemDetails = ctx =>
    {
        previous?.Invoke(ctx);
        if (ctx.HttpContext.Request.Path.Value?.EndsWith("/callback/complete", StringComparison.OrdinalIgnoreCase) == true)
        {
            ctx.HttpContext.Response.Headers.CacheControl = "no-store";
            ctx.HttpContext.Response.Headers["Referrer-Policy"] = "no-referrer";
        }
    };
});
builder.Services.AddScoped<IValidator<RegisterRequest>, RegisterRequestValidator>();
builder.Services.AddScoped<IValidator<CompleteRegistrationRequest>, CompleteRegistrationRequestValidator>();
builder.Services.AddScoped<IValidator<VerifyEmailRequest>, VerifyEmailRequestValidator>();
builder.Services.AddScoped<IValidator<RequestEmailChangeRequest>, RequestEmailChangeRequestValidator>();
builder.Services.AddScoped<IValidator<ChangePhoneRequest>, ChangePhoneRequestValidator>();
builder.Services.AddScoped<IValidator<TotpSetupRequest>, TotpSetupRequestValidator>();
builder.Services.AddScoped<IValidator<TotpCodeRequest>, TotpCodeRequestValidator>();
builder.Services.AddScoped<IValidator<SecondFactorRequest>, SecondFactorRequestValidator>();
builder.Services.AddScoped<IValidator<EmailOtpSendRequest>, EmailOtpSendRequestValidator>();
builder.Services.AddScoped<IValidator<EmailOtpCodeRequest>, EmailOtpCodeRequestValidator>();
builder.Services.AddScoped<IValidator<EmailOtpLoginSendRequest>, EmailOtpLoginSendRequestValidator>();
builder.Services.AddScoped<IValidator<LoginRequest>, LoginRequestValidator>();
builder.Services.AddScoped<IValidator<TwoFactorLoginRequest>, TwoFactorLoginRequestValidator>();
builder.Services.AddScoped<IValidator<ForgotPasswordRequest>, ForgotPasswordRequestValidator>();
builder.Services.AddScoped<IValidator<ResetPasswordRequest>, ResetPasswordRequestValidator>();
builder.Services.AddScoped<IValidator<ChangePasswordRequest>, ChangePasswordRequestValidator>();
builder.Services.AddScoped<IValidator<SetPasswordRequest>, SetPasswordRequestValidator>();
builder.Services.AddScoped<IValidator<LogoutAllDevicesRequest>, LogoutAllDevicesRequestValidator>();
builder.Services.AddScoped<IValidator<UpdateMemberProfileRequest>, UpdateMemberProfileRequestValidator>();
builder.Services.AddScoped<IValidator<SendSmsOtpRequest>, SendSmsOtpRequestValidator>();
builder.Services.AddScoped<IValidator<VerifyPhoneRequest>, VerifyPhoneRequestValidator>();

// ponytail: 容器化本機驗證環境沒有 TLS 終止，Secure Cookie 在純 HTTP 下無法寫入；
// 以設定檔控制而非寫死，正式環境維持預設安全值，docker-compose 才需要放寬。
var requireHttps = builder.Configuration.GetValue("Auth:RequireHttps", true);
var cookieDomain = builder.Configuration["Auth:CookieDomain"] ?? ".1111.com.tw";

// 與 developer-api、demo-hub 共用 Application Name（auth-platform）與金鑰目錄以持久化 Data Protection 金鑰環；
// identity-api 用於 Session Cookie、TOTP 密鑰與票證加解密，developer-api／demo-hub 則各自用於加解密 API Secret／Client Secret（授權端點已併入 identity-api，ADR 0013）。
var dataProtection = builder.Services.AddDataProtection().SetApplicationName("auth-platform");
if (builder.Configuration["Auth:DataProtectionKeyDirectory"] is { Length: > 0 } dataProtectionKeyDirectory)
{
    dataProtection.PersistKeysToFileSystem(new DirectoryInfo(dataProtectionKeyDirectory));
}

// 非開發環境必須持久化金鑰環：否則重啟後已加密保存的資料（TOTP 密鑰）無法解密。
if (!builder.Environment.IsDevelopment() && string.IsNullOrWhiteSpace(builder.Configuration["Auth:DataProtectionKeyDirectory"]))
{
    throw new InvalidOperationException("非開發環境必須設定 Auth:DataProtectionKeyDirectory（Data Protection 金鑰環須持久化，且與 auth-server 共用），否則重啟後 會員的 TOTP 密鑰與 Session Cookie 將無法解密。");
}

const string DualScheme = "DualScheme";

builder.Services.AddAuthentication(options =>
{
    options.DefaultScheme = DualScheme;
    options.DefaultAuthenticateScheme = DualScheme;
    options.DefaultChallengeScheme = DualScheme;
})
.AddPolicyScheme(DualScheme, "Cookie or Bearer", options =>
{
    options.ForwardDefaultSelector = context =>
    {
        var authHeader = context.Request.Headers.Authorization.FirstOrDefault();
        if (authHeader?.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) == true)
        {
            return JwtBearerDefaults.AuthenticationScheme;
        }
        return CookieAuthenticationDefaults.AuthenticationScheme;
    };
})
.AddCookie(options =>
{
    options.Cookie.Name = ".AspNetCore.Cookies";
    if (!string.IsNullOrWhiteSpace(cookieDomain))
    {
        options.Cookie.Domain = cookieDomain;
    }
    options.Cookie.HttpOnly = true;
    options.Cookie.SecurePolicy = requireHttps ? CookieSecurePolicy.Always : CookieSecurePolicy.SameAsRequest;
    options.Cookie.SameSite = SameSiteMode.Lax;
    // ADR-0012：期限由伺服器端 Session 判定；Cookie 在有活動且距上次簽發滿節流間隔時重發，到期時間一律為最後活動 + 14 天。
    options.ExpireTimeSpan = SessionPolicy.IdleTimeout;
    options.SlidingExpiration = false;
    options.Events.OnRedirectToLogin = async context =>
    {
        context.Response.StatusCode = StatusCodes.Status401Unauthorized;
        var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails = new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/unauthorized",
                Title = "未提供有效 Session Cookie 或會話已逾期失效",
                Status = StatusCodes.Status401Unauthorized,
            },
        });
    };
    options.Events.OnRedirectToAccessDenied = async context =>
    {
        context.Response.StatusCode = StatusCodes.Status403Forbidden;
        var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
        await problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = context.HttpContext,
            ProblemDetails = new ProblemDetails
            {
                Type = "https://auth.1111.com.tw/errors/forbidden",
                Title = "目前身分不允許存取此資源",
                Status = StatusCodes.Status403Forbidden,
            },
        });
    };
    options.Events.OnValidatePrincipal = async context =>
    {
        // ADR-0002：每次驗證請求時比對 Cookie 中攜帶的安全戳記與資料庫最新值，
        // 密碼變更/重設後戳記已刷新，不一致即代表此 Session 已被使用者本人或系統主動註銷。
        //
        // 刻意不加 Cache：ADR-0002 的決策是「立即失效」，任何 TTL 快取都會重新製造一段
        // 「密碼已重設但舊 Cookie 仍可用」的視窗，直接違背這條 ADR 存在的目的。這裡查的是
        // members 表以主鍵 Id 查詢的單欄位索引掃描，屬於次毫秒等級的開銷，且只在已通過
        // Cookie 簽章驗證、確實帶有效身分的請求上執行，不是隨意可觸發的放大攻擊面；除非之後
        // 有實測數據證明它是瓶頸，否則不值得用快取換取安全性下降。
        //
        // 缺少 claim（例如遠早於此機制上線、格式較舊的殘留 Cookie）一律視為失效並要求重新登入，
        // 這是刻意的 fail-closed 設計，不是需要相容處理的缺陷：沒有戳記代表無法驗證這個 Session
        // 是否仍然有效，放行反而等於製造一條繞過安全戳記檢查的後門。
        var memberIdText = context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier);
        var stampInCookie = context.Principal?.FindFirstValue(SecurityStampClaimTypes.ClaimType);

        if (memberIdText is null || stampInCookie is null || !Guid.TryParse(memberIdText, out var memberId))
        {
            context.RejectPrincipal();
            return;
        }

        var dbContext = context.HttpContext.RequestServices.GetRequiredService<IdentityApiDbContext>();
        var currentStamp = await dbContext.Members
            .Where(member => member.Id == memberId)
            .Select(member => member.SecurityStamp)
            .SingleOrDefaultAsync(context.HttpContext.RequestAborted);

        if (currentStamp is null || currentStamp != stampInCookie)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
            return;
        }

        // ADR-0012：Session 是否有效以伺服器端為準。缺少 Session 識別碼的舊格式 Cookie 同樣 fail-closed。
        var sessionCheck = Guid.TryParse(context.Principal!.FindFirstValue(SessionClaimTypes.ClaimType), out var sessionId)
            ? await context.HttpContext.RequestServices.GetRequiredService<SessionStore>()
                .CheckAsync(sessionId, memberId, context.HttpContext.RequestAborted)
            : SessionCheck.Invalid;

        if (sessionCheck == SessionCheck.Invalid)
        {
            context.RejectPrincipal();
            await context.HttpContext.SignOutAsync(CookieAuthenticationDefaults.AuthenticationScheme);
        }
        // 另看 Cookie 自己的簽發時間：第三方換票或呼叫 API 可能剛更新過 Session，網頁請求就只得到 Active。
        else if (sessionCheck == SessionCheck.Touched
                 || (context.Properties.IssuedUtc is { } issuedAt
                     && SessionPolicy.ShouldTouch(issuedAt, context.HttpContext.RequestServices.GetRequiredService<TimeProvider>().GetUtcNow())))
        {
            context.ShouldRenew = true;
        }
    };
})
.AddJwtBearer(options =>
{
    // 授權伺服器就在同一個行程（ADR 0013）：直接用本行程的簽章金鑰與 Issuer 驗證，不再透過 HTTP 向自己取 Discovery／JWKS。
    options.RequireHttpsMetadata = builder.Configuration.GetValue("Auth:RequireHttps", true);
    options.MapInboundClaims = false;
    options.TokenValidationParameters.ValidateAudience = false;
    if ((builder.Configuration["Auth:Issuer"] ?? builder.Configuration["Auth:Authority"]) is { Length: > 0 } issuer)
    {
        // OpenIddict 簽出的 iss 是 Uri 的正規形式（主機後帶斜線）；設定值沒帶斜線時，原字串比對會讓所有 Token 回 401。
        var localConfiguration = new OpenIdConnectConfiguration { Issuer = new Uri(issuer).AbsoluteUri };
        localConfiguration.SigningKeys.Add(KeyStore.LoadOrCreateSigningKey(builder.Configuration["Auth:KeyDirectory"] ?? "."));
        options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(localConfiguration);
    }
    options.Events = new JwtBearerEvents
    {
        // ADR-0012、0018：會員授權的 Token 帶 sid，每次請求查詢 Session（與 Cookie 同一套規則與節流）；沒有 sid 的升版前 Token 放行到到期。
        // sid 存在但格式不正確、查無資料、屬於其他會員或已失效，一律 fail-closed。
        OnTokenValidated = async context =>
        {
            var principal = context.Principal!;
            if (principal.FindFirstValue("sid") is not { } sid)
            {
                return;
            }

            var check = Guid.TryParse(sid, out var sessionId) && Guid.TryParse(principal.FindFirstValue("sub"), out var memberId)
                ? await context.HttpContext.RequestServices.GetRequiredService<SessionStore>()
                    .CheckAsync(sessionId, memberId, context.HttpContext.RequestAborted)
                : SessionCheck.Invalid;
            if (check == SessionCheck.Invalid)
            {
                context.Fail("Session 已失效");
            }
        },
        OnChallenge = async context =>
        {
            context.HandleResponse();
            context.Response.StatusCode = StatusCodes.Status401Unauthorized;
            var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
            await problemDetailsService.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context.HttpContext,
                ProblemDetails = new ProblemDetails
                {
                    Type = "https://auth.1111.com.tw/errors/unauthorized",
                    Title = "未授權：未提供有效 Bearer Token 或 Token 已過期失效",
                    Status = StatusCodes.Status401Unauthorized,
                },
            });
        },
        OnForbidden = async context =>
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            var problemDetailsService = context.HttpContext.RequestServices.GetRequiredService<IProblemDetailsService>();
            await problemDetailsService.WriteAsync(new ProblemDetailsContext
            {
                HttpContext = context.HttpContext,
                ProblemDetails = new ProblemDetails
                {
                    Type = "https://auth.1111.com.tw/errors/forbidden",
                    Title = "權限不足：目前 Token 不允許存取此資源",
                    Status = StatusCodes.Status403Forbidden,
                },
            });
        },
    };
});
builder.Services.AddAuthorization(options =>
{
    options.AddPolicy("ProfileAccess", policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context =>
        {
            // Cookie 鑑權（第一方瀏覽器會話）：擁有完整個人檔案存取權限
            if (context.User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme)
            {
                return true;
            }

            // Bearer Token 鑑權：必須具備 profile scope
            var scopes = context.User.FindAll("scope")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            return scopes.Contains("profile");
        }));

    options.AddPolicy("ProfileWriteAccess", policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(async context =>
        {
            // Cookie 鑑權（第一方瀏覽器會話）：擁有完整個人檔案寫入權限
            if (context.User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme)
            {
                return true;
            }

            // Bearer Token 鑑權：必須具備 profile scope，且為第一方 Client（ConsentType == Implicit）
            var scopes = context.User.FindAll("scope")
                .SelectMany(c => c.Value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
            if (!scopes.Contains(OpenIddictConstants.Scopes.Profile))
            {
                return false;
            }

            var clientId = context.User.FindFirstValue(OpenIddictConstants.Claims.ClientId);
            if (string.IsNullOrEmpty(clientId) || context.Resource is not HttpContext httpContext)
            {
                return false;
            }

            var applications = httpContext.RequestServices.GetRequiredService<IOpenIddictApplicationManager>();
            var application = await applications.FindByClientIdAsync(clientId, httpContext.RequestAborted);
            return application is not null
                && await applications.GetConsentTypeAsync(application, httpContext.RequestAborted) == OpenIddictConstants.ConsentTypes.Implicit;
        }));

    options.AddPolicy(AdministratorAccess.Policy, AdministratorAccess.Configure);
    options.AddPolicy(AdministratorAccess.MemberManagementPolicy, AdministratorAccess.ConfigureMemberManagement);

    options.AddPolicy("FirstPartyOnly", policy => policy
        .RequireAuthenticatedUser()
        .RequireAssertion(context =>
        {
            // 高敏感帳號治理操作（修改密碼、已連結應用程式管理）：僅限第一方瀏覽器會話 (Cookie) 存取
            return context.User.Identity?.AuthenticationType == CookieAuthenticationDefaults.AuthenticationScheme;
        }));
});

builder.Services.AddDbContext<IdentityApiDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("DefaultConnection")
                      ?? builder.Configuration.GetConnectionString("MemberApiDb"))
        .UseSnakeCaseNamingConvention());

builder.Services.AddMemberHealthChecks(builder.Configuration);
builder.Services.AddScoped<IMemberRepository, MemberRepository>();
builder.Services.AddScoped<IAdministratorRepository, AdministratorRepository>();
builder.Services.AddScoped<IConnectedAppRepository, ConnectedAppRepository>();
builder.Services.AddScoped<RegisterMemberHandler>();
builder.Services.AddScoped<CompleteRegistrationHandler>();
builder.Services.AddScoped<VerifyEmailHandler>();
builder.Services.AddScoped<LoginHandler>();
builder.Services.AddScoped<LoginChallengeIssuer>();
builder.Services.AddScoped<SocialLoginHandler>();
builder.Services.AddScoped<SocialCallbackHandler>();
builder.Services.AddScoped<SocialSignupHandler>();
builder.Services.AddScoped<SocialIdentityHandler>();
builder.Services.AddScoped<ForgotPasswordHandler>();
builder.Services.AddScoped<ResetPasswordHandler>();
builder.Services.AddScoped<IGetMemberProfileHandler, GetMemberProfileHandler>();
builder.Services.AddScoped<IUpdateMemberProfileHandler, UpdateMemberProfileHandler>();
builder.Services.AddScoped<IChangePasswordHandler, ChangePasswordHandler>();
builder.Services.AddScoped<SetPasswordHandler>();
builder.Services.AddScoped<LogoutAllDevicesHandler>();
builder.Services.AddScoped<ListLoginAttemptsHandler>();
builder.Services.AddScoped<SessionDevicesHandler>();
builder.Services.AddScoped<EmailChangeHandler>();
builder.Services.AddScoped<ChangePhoneHandler>();
builder.Services.AddScoped<EmailOtpHandler>();
builder.Services.AddScoped<TwoFactorHandler>();
builder.Services.AddScoped<LoginTwoFactorHandler>();
builder.Services.AddScoped<LoginAttemptRecorder>();
builder.Services.AddHttpContextAccessor();
// 地理位置：本機 GeoLite2 資料庫（不進 Git，見 docs/geoip-setup.md）；缺檔時地點為未知，不影響登入。
builder.Services.AddSingleton<IGeoIpLookup>(provider => new MaxMindGeoIpLookup(
    builder.Configuration["GeoIp:DatabasePath"], provider.GetRequiredService<ILogger<MaxMindGeoIpLookup>>()));
builder.Services.AddScoped<IListConnectedAppsHandler, ListConnectedAppsHandler>();
builder.Services.AddScoped<IRevokeConnectedAppHandler, RevokeConnectedAppHandler>();
builder.Services.AddScoped<IRevokeConnectedAppFieldHandler, RevokeConnectedAppFieldHandler>();
builder.Services.AddSingleton<SmsOtpLockGate>();
builder.Services.AddScoped<SendSmsOtpHandler>();
builder.Services.AddScoped<VerifyPhoneHandler>();
builder.Services.AddScoped<IPasswordHasher<Member>, PasswordHasher<Member>>();
builder.Services.Configure<SmtpOptions>(builder.Configuration.GetSection(SmtpOptions.SectionName));
builder.Services.AddSingleton<LoggingEmailSender>();
builder.Services.AddSingleton<SmtpEmailSender>();
builder.Services.AddSingleton<IEmailSender>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var emailProvider = config["Email:Provider"] ?? "Smtp";
    return builder.Environment.IsDevelopment()
        && string.Equals(emailProvider, "Logging", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<LoggingEmailSender>()
        : sp.GetRequiredService<SmtpEmailSender>();
});
builder.Services.AddHostedService<EmailDispatchWorker>();
if (builder.Configuration.GetValue("Purge:ExpiredRecordsEnabled", true))
{
    builder.Services.AddHostedService<ExpiredRecordPurgeWorker>();
}
if (builder.Configuration.GetValue("LoginHistory:PurgeEnabled", true))
{
    builder.Services.AddHostedService<LoginAttemptPurgeWorker>();
}
if (builder.Configuration.GetValue("Ldap:ReconciliationEnabled", true))
{
    builder.Services.AddHostedService<LdapReconciliationWorker>();
}
builder.Services.Configure<MitakeSmsOptions>(builder.Configuration.GetSection(MitakeSmsOptions.SectionName));
builder.Services.AddHttpClient<MitakeSmsSender>((sp, client) =>
{
    var options = sp.GetRequiredService<IOptions<MitakeSmsOptions>>().Value;
    if (options.TimeoutSeconds > 0)
    {
        client.Timeout = TimeSpan.FromSeconds(options.TimeoutSeconds);
    }
}).RemoveAllLoggers(); // 內建請求日誌會寫出傳輸例外物件；失敗一律由 SendSmsOtpHandler 記零個資欄位
builder.Services.AddSingleton<LoggingSmsSender>();
builder.Services.AddTransient<ISmsSender>(sp =>
{
    var config = sp.GetRequiredService<IConfiguration>();
    var smsProvider = config["Sms:Provider"] ?? "Mitake";
    return builder.Environment.IsDevelopment()
        && string.Equals(smsProvider, "Logging", StringComparison.OrdinalIgnoreCase)
        ? sp.GetRequiredService<LoggingSmsSender>()
        : sp.GetRequiredService<MitakeSmsSender>();
});
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddScoped<SessionStore>();
builder.Services.AddSingleton<SetupToken>();
builder.Services.AddScoped<FirstAdminSetupHandler>();
builder.Services.AddScoped<IValidator<CreateFirstAdminRequest>, CreateFirstAdminRequestValidator>();
builder.Services.AddScoped<ISmsOtpService, SmsOtpService>();
builder.Services.AddScoped<AdministratorHandler>();
builder.Services.AddScoped<IValidator<AdministratorChangeRequest>, AdministratorChangeRequestValidator>();
builder.Services.AddScoped<MemberSuspensionHandler>();
builder.Services.AddScoped<IValidator<MemberSuspensionRequest>, MemberSuspensionRequestValidator>();
builder.Services.AddScoped<IValidator<MemberReinstatementRequest>, MemberReinstatementRequestValidator>();
builder.Services.AddScoped<CreateEmployeeHandler>();
builder.Services.AddScoped<IValidator<CreateEmployeeRequest>, CreateEmployeeRequestValidator>();
builder.Services.AddScoped<EmployeeManagementHandler>();
builder.Services.AddScoped<IValidator<ResetEmployeePasswordRequest>, ResetEmployeePasswordRequestValidator>();
builder.Services.AddScoped<IValidator<ChangeEmployeeEmailRequest>, ChangeEmployeeEmailRequestValidator>();
builder.Services.AddOAuthServer(builder.Configuration, requireHttps);
builder.Services.AddSocialLogin(builder.Configuration, requireHttps);

var app = builder.Build();

foreach (var warning in app.Services.GetRequiredService<IdentityApi.Social.SocialProviderCatalog>().Warnings)
{
    app.Logger.LogWarning("{Warning}", warning);
}

if (!app.Environment.IsDevelopment())
{
    if (string.Equals(app.Configuration["Email:Provider"], "Logging", StringComparison.OrdinalIgnoreCase))
    {
        app.Logger.LogWarning("非開發環境不允許使用 LoggingEmailSender，已自動改用 SmtpEmailSender。");
    }

    if (string.Equals(app.Configuration["Sms:Provider"], "Logging", StringComparison.OrdinalIgnoreCase))
    {
        app.Logger.LogWarning("非開發環境不允許使用 LoggingSmsSender，已自動改用 MitakeSmsSender。");
    }
}

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

app.UseForwardedHeaders();
app.UseExceptionHandler();

if (requireHttps)
{
    app.UseHttpsRedirection();
}

app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();

app.MapControllers();
app.MapMemberHealthChecks();

using (var scope = app.Services.CreateScope())
{
    await scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Database.MigrateAsync();
    await scope.ServiceProvider.MigrateAndSeedOAuthAsync(builder.Configuration);

    // #107、#123：沒有任何超級管理員時，每次啟動發一把新的啟動權杖並印在日誌。
    if (!await scope.ServiceProvider.GetRequiredService<IdentityApiDbContext>().Members.AnyAsync(member => member.Role == MemberRoles.SuperAdmin))
    {
        app.Logger.LogWarning(
            new EventId(1070, "SetupTokenIssued"),
            "尚無超級管理員。請至管理後台的初始設定頁，以啟動權杖建立第一位超級管理員：{SetupToken}",
            app.Services.GetRequiredService<SetupToken>().Issue());
    }
}

await app.RunAsync();

public partial class Program
{
}
