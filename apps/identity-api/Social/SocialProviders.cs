using IdentityApi.OAuth;
using OpenIddict.Client;

namespace IdentityApi.Social;

// 社群登入提供者的設定（環境變數 Social__{Name}__Enabled / ClientId / ClientSecret / Issuer）。
// 未啟用或缺少 Client ID／Secret 的提供者視同不存在：不出現在清單，登入端點回 404。
public sealed record SocialProvider(string Name, Uri Issuer, string ClientId, string ClientSecret)
{
    public string CallbackPath => $"/api/v1/auth/external/{this.Name}/callback";
}

public sealed class SocialProviderCatalog(IReadOnlyList<SocialProvider> providers)
{
    public IReadOnlyList<SocialProvider> Providers { get; } = providers;

    public SocialProvider? Find(string name) =>
        this.Providers.FirstOrDefault(provider => provider.Name.Equals(name, StringComparison.Ordinal));

    // 第一階段只有 Google；Issuer 可由設定覆寫，測試藉此改指向假提供者。
    private static readonly Dictionary<string, string> DefaultIssuers = new() { ["google"] = "https://accounts.google.com/" };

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

            providers.Add(new SocialProvider(name, new Uri(section["Issuer"] ?? defaultIssuer), clientId, clientSecret));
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

            foreach (var provider in catalog.Providers)
            {
                var registration = new OpenIddictClientRegistration
                {
                    ProviderName = provider.Name,
                    Issuer = provider.Issuer,
                    ClientId = provider.ClientId,
                    ClientSecret = provider.ClientSecret,
                    RedirectUri = new Uri(provider.CallbackPath, UriKind.Relative),
                };
                registration.Scopes.UnionWith(["openid", "email", "profile"]);
                options.AddRegistration(registration);
            }
        });

        return services;
    }
}
