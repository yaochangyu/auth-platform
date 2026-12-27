using Microsoft.EntityFrameworkCore;
using OpenIddict.Abstractions;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.OAuth;

// 授權伺服器（OpenIddict）併入會員中心同一個主機（ADR 0013）：對外網域、issuer 與端點路徑不變。
// 登入 Cookie 與驗證由會員中心的 Cookie 方案負責，這裡不再另外註冊。
public static class OAuthServerExtensions
{
    public static IServiceCollection AddOAuthServer(this IServiceCollection services, IConfiguration configuration, bool requireHttps)
    {
        var keyDirectory = configuration["Auth:KeyDirectory"] ?? ".";

        services.AddSingleton<ConsentTicketService>();
        services.AddScoped<FieldConsentService>();
        services.AddScoped<IMemberDirectory, DatabaseMemberDirectory>();
        services.AddScoped<ISessionDirectory, DatabaseSessionDirectory>();

        services.AddDbContext<AuthServerDbContext>(options =>
        {
            options.UseNpgsql(
                    configuration.GetConnectionString("DefaultConnection") ?? configuration.GetConnectionString("MemberApiDb"),
                    npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
                .UseSnakeCaseNamingConvention();
            options.UseOpenIddict();
        });

        services.AddOpenIddict()
            .AddCore(options =>
            {
                options.UseEntityFrameworkCore().UseDbContext<AuthServerDbContext>();
                options.ReplaceApplicationManager(typeof(MultiSecretApplicationManager<>));

                // Client 設定與 Secret 由 developer-api 在另一個行程寫入；快取只會在本行程內失效，
                // 開著會讓輪替、作廢的結果延遲生效，所以停用（每次驗證直接讀資料庫）。
                options.DisableEntityCaching();
            })
            .AddServer(options =>
            {
                options.SetAuthorizationEndpointUris("/connect/authorize")
                    .SetTokenEndpointUris("/connect/token")
                    .SetUserInfoEndpointUris("/connect/userinfo")
                    .SetRevocationEndpointUris("/connect/revocation")
                    .SetConfigurationEndpointUris("/.well-known/openid-configuration")
                    .SetJsonWebKeySetEndpointUris("/.well-known/jwks.json");

                // 固定 issuer，避免經 Proxy/容器時由 Host header 推導而漂移；未設定才依請求推導（本機/測試）。
                if (configuration["Auth:Issuer"] is { Length: > 0 } issuer)
                {
                    options.SetIssuer(new Uri(issuer));
                }

                options.AllowAuthorizationCodeFlow()
                    .AllowRefreshTokenFlow()
                    .AllowClientCredentialsFlow()
                    .RequireProofKeyForCodeExchange()
                    .RegisterScopes(Scopes.OpenId, Scopes.Profile, Scopes.Email, Scopes.OfflineAccess, AuthScopes.DeveloperApi, AuthScopes.AdminApi)
                    .RegisterClaims(Claims.Subject, Claims.Email, Claims.EmailVerified, Claims.Nickname, Claims.UpdatedAt, "account_type")
                    .SetAuthorizationCodeLifetime(TimeSpan.FromMinutes(1))
                    .SetAccessTokenLifetime(TimeSpan.FromMinutes(15))
                    .SetRefreshTokenLifetime(TimeSpan.FromDays(30))
                    // 預設有 30 秒寬限：舊 Refresh Token 仍可重複使用而不被視為外洩。ADR 0006 要求一律偵測，故歸零。
                    .SetRefreshTokenReuseLeeway(TimeSpan.Zero);
                options.Configure(server =>
                {
                    server.CodeChallengeMethods.Clear();
                    server.CodeChallengeMethods.Add(CodeChallengeMethods.Sha256);
                });
                options.AddSigningKey(KeyStore.LoadOrCreateSigningKey(keyDirectory))
                    .AddEncryptionKey(KeyStore.LoadOrCreateEncryptionKey(keyDirectory))
                    .DisableAccessTokenEncryption();

                var aspNetCore = options.UseAspNetCore().EnableAuthorizationEndpointPassthrough().EnableTokenEndpointPassthrough().EnableUserInfoEndpointPassthrough();
                if (!requireHttps)
                {
                    aspNetCore.DisableTransportSecurityRequirement();
                }
            })
            .AddValidation(options =>
            {
                options.UseLocalServer();
                options.UseAspNetCore();
            });

        return services;
    }

    // 種子資料每次啟動都會更新既有 Client；多個實例同時啟動（滾動部署、平行測試）會互相死結，以資料庫層級的 Advisory Lock 序列化。
    private const long SeedLockKey = 0x4F417574685365; // "OAuthSe"

    public static async Task MigrateAndSeedOAuthAsync(this IServiceProvider services, IConfiguration configuration)
    {
        var dbContext = services.GetRequiredService<AuthServerDbContext>();
        await dbContext.Database.MigrateAsync();

        await dbContext.Database.OpenConnectionAsync();
        try
        {
            await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_lock({SeedLockKey})");
            try
            {
                await ClientSeeder.SeedAsync(services.GetRequiredService<IOpenIddictApplicationManager>(), dbContext, configuration["Auth:DemoClientSecret"], configuration);
            }
            finally
            {
                await dbContext.Database.ExecuteSqlAsync($"select pg_advisory_unlock({SeedLockKey})");
            }
        }
        finally
        {
            await dbContext.Database.CloseConnectionAsync();
        }
    }
}
