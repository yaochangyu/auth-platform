using IdentityApi.OAuth;
using OpenIddict.Client;

namespace IdentityApi.Social;

// 社群登入提供者的設定（環境變數 Social__{Name}__Enabled / ClientId / ClientSecret / Issuer / 選填 RequestEmail）。
// 未啟用或缺少 Client ID／Secret 的提供者視同不存在：不出現在清單，登入端點回 404。
public sealed record SocialProvider(string Name, Uri Issuer, string ClientId, string ClientSecret, bool TrustsEmailVerified, string? Tenant = null, bool RequestEmail = true)
{
    // OpenIddict 註冊時使用的提供者名稱（整合版的名稱為 Microsoft）。
    public string RegistrationName => this.Tenant is not null ? "Microsoft" : this.Name;

    public string CallbackPath => $"/api/v1/auth/external/{this.Name}/callback";
}

public sealed class SocialProviderCatalog(IReadOnlyList<SocialProvider> providers)
{
    public IReadOnlyList<SocialProvider> Providers { get; } = providers;

    public SocialProvider? Find(string name) =>
        this.Providers.FirstOrDefault(provider => provider.Name.Equals(name, StringComparison.Ordinal));

    // Issuer 可由設定覆寫，測試藉此改指向假提供者。
    private static readonly Dictionary<string, string> DefaultIssuers = new()
    {
        ["google"] = "https://accounts.google.com/",
        ["microsoft"] = "https://login.microsoftonline.com/common/v2.0",
        ["line"] = "https://access.line.me",
    };

    // Microsoft 與 LINE 的 email 無法確定已驗證（帳號預先佔用風險），一律視為未驗證，永遠不會自動綁定。
    private static readonly HashSet<string> EmailVerifiedTrusted = ["google"];

    public static SocialProviderCatalog FromConfiguration(IConfiguration configuration)
    {
        var providers = new List<SocialProvider>();
        foreach (var (name, defaultIssuer) in DefaultIssuers)
        {
            var section = configuration.GetSection($"Social:{char.ToUpperInvariant(name[0])}{name[1..]}");
            var clientId = section["ClientId"];
            var clientSecret = section["ClientSecret"];
            if (!section.GetValue("Enabled", false) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                continue;
            }

            providers.Add(new SocialProvider(
                name,
                new Uri(section["Issuer"] ?? defaultIssuer),
                clientId,
                clientSecret,
                EmailVerifiedTrusted.Contains(name),
                section["Issuer"] is null && name == "microsoft" ? section["Tenant"] ?? "common" : null,
                section.GetValue("RequestEmail", true)));
        }

        return new SocialProviderCatalog(providers);
    }
}

public static class SocialLoginExtensions
{
    // 以 OpenIddict Client 處理 state、nonce、PKCE 與 id_token 簽章驗證；回呼端點交給控制器（passthrough）。
    public static IServiceCollection AddSocialLogin(this IServiceCollection services, IConfiguration configuration, bool requireHttps)
    {
        var catalog = SocialProviderCatalog.FromConfiguration(configuration);
        var keyDirectory = configuration["Auth:KeyDirectory"] ?? ".";
        services.AddSingleton(catalog);

        // 沒有任何已啟用的提供者時不註冊 OpenIddict Client（它要求至少有一個回呼端點才能啟動）；
        // 提供者清單為空、登入端點一律 404，控制器不會碰到 Client 的驗證流程。
        if (catalog.Providers.Count == 0)
        {
            return services;
        }

        services.AddOpenIddict().AddClient(options =>
        {
            options.AllowAuthorizationCodeFlow();

            // state 權杖的簽章與加密沿用授權伺服器的金鑰檔：重啟或多實例（共用金鑰目錄）都能解開進行中的登入。
            options.AddSigningKey(KeyStore.LoadOrCreateSigningKey(keyDirectory))
                .AddEncryptionKey(KeyStore.LoadOrCreateEncryptionKey(keyDirectory));

            options.SetRedirectionEndpointUris(catalog.Providers.Select(provider => provider.CallbackPath).ToArray());

            // 錯誤回應（state 不符、使用者取消、id_token 驗證失敗…）也交給控制器，統一導回登入頁，不讓 OpenIddict 直接回純文字 400。
            var aspNetCore = options.UseAspNetCore().EnableRedirectionEndpointPassthrough().EnableErrorPassthrough();
            if (!requireHttps)
            {
                aspNetCore.DisableTransportSecurityRequirement();
            }

            options.UseSystemNetHttp();

            // LINE Discovery 僅公開 ES256 公鑰，Token 端點預設回傳 HS256；僅依提供者名稱附加 id_token_key_type=JWK 改以 ES256 簽發。
            options.AddEventHandler<OpenIddictClientEvents.PrepareTokenRequestContext>(builder =>
                builder.UseInlineHandler(context =>
                {
                    if (string.Equals(context.Registration.ProviderName, "line", StringComparison.Ordinal))
                    {
                        context.Request["id_token_key_type"] = "JWK";
                    }

                    return default;
                }));

            foreach (var provider in catalog.Providers)
            {
                // Microsoft 個人與組織帳號共用的 "common" 端點，id_token 的 issuer 依登入者所屬租戶而不同，
                // 一般 OIDC 註冊會因 issuer 不符而拒絕；改用 OpenIddict 的 Microsoft 整合處理租戶置換。
                // 設定了 Issuer（測試的假提供者）時走一般註冊。
                if (provider.Tenant is not null)
                {
                    options.UseWebProviders().AddMicrosoft(microsoft => microsoft
                        .SetClientId(provider.ClientId)
                        .SetClientSecret(provider.ClientSecret)
                        .SetRedirectUri(new Uri(provider.CallbackPath, UriKind.Relative))
                        .SetTenant(provider.Tenant)
                        .AddScopes("openid", "email", "profile"));
                    continue;
                }

                var registration = new OpenIddictClientRegistration
                {
                    ProviderName = provider.Name,
                    Issuer = provider.Issuer,
                    ClientId = provider.ClientId,
                    ClientSecret = provider.ClientSecret,
                    RedirectUri = new Uri(provider.CallbackPath, UriKind.Relative),
                };
                registration.Scopes.UnionWith(provider.RequestEmail
                    ? ["openid", "email", "profile"]
                    : ["openid", "profile"]);
                options.AddRegistration(registration);
            }
        });

        return services;
    }
}
