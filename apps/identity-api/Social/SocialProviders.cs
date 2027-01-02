using System.Security.Cryptography;
using System.IdentityModel.Tokens.Jwt;
using IdentityApi.OAuth;
using Microsoft.AspNetCore;
using Microsoft.IdentityModel.Tokens;
using OpenIddict.Abstractions;
using OpenIddict.Client;

namespace IdentityApi.Social;

// 社群登入提供者的設定（環境變數 Social__{Name}__Enabled / ClientId / ClientSecret / Issuer）。
// 未啟用或缺少 Client ID／Secret 的提供者視同不存在：不出現在清單，登入端點回 404。
public sealed record SocialProvider(
    string Name,
    Uri Issuer,
    string ClientId,
    string ClientSecret,
    bool TrustsEmailVerified,
    string? Tenant = null,
    AppleClientCredentials? Apple = null)
{
    // OpenIddict 註冊時使用的提供者名稱（整合版的名稱為 Microsoft）。
    public string RegistrationName => this.Tenant is not null ? "Microsoft" : this.Name;

    public string CallbackPath => $"/api/v1/auth/external/{this.Name}/callback";
}

public sealed record AppleClientCredentials(string TeamId, string KeyId, ECDsaSecurityKey SigningKey);

public sealed class SocialProviderCatalog(IReadOnlyList<SocialProvider> providers, IReadOnlyList<string>? warnings = null)
{
    public IReadOnlyList<SocialProvider> Providers { get; } = providers;

    public IReadOnlyList<string> Warnings { get; } = warnings ?? [];

    public SocialProvider? Find(string name) =>
        this.Providers.FirstOrDefault(provider => provider.Name.Equals(name, StringComparison.Ordinal));

    // 第一階段只有 Google；Issuer 可由設定覆寫，測試藉此改指向假提供者。
    private static readonly Dictionary<string, string> DefaultIssuers = new()
    {
        ["google"] = "https://accounts.google.com/",
        ["microsoft"] = "https://login.microsoftonline.com/common/v2.0",
    };

    // Microsoft 的 email 無法確定已驗證（已知的帳號預先佔用風險），一律視為未驗證，永遠不會自動綁定。
    private static readonly HashSet<string> EmailVerifiedTrusted = ["google", "apple"];

    public static SocialProviderCatalog FromConfiguration(IConfiguration configuration)
    {
        var providers = new List<SocialProvider>();
        var warnings = new List<string>();
        foreach (var (name, defaultIssuer) in DefaultIssuers)
        {
            var section = configuration.GetSection($"Social:{char.ToUpperInvariant(name[0])}{name[1..]}");
            var clientId = section["ClientId"];
            var clientSecret = section["ClientSecret"];
            if (!section.GetValue("Enabled", false) || string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(clientSecret))
            {
                continue;
            }

            providers.Add(new SocialProvider(name, new Uri(section["Issuer"] ?? defaultIssuer), clientId, clientSecret, EmailVerifiedTrusted.Contains(name), section["Issuer"] is null && name == "microsoft" ? section["Tenant"] ?? "common" : null));
        }

        TryLoadApple(configuration.GetSection("Social:Apple"), providers, warnings);
        return new SocialProviderCatalog(providers, warnings);
    }

    private static void TryLoadApple(IConfigurationSection section, List<SocialProvider> providers, List<string> warnings)
    {
        if (!section.GetValue("Enabled", false))
        {
            return;
        }

        var clientId = section["ClientId"];
        var teamId = section["TeamId"];
        var keyId = section["KeyId"];
        if (string.IsNullOrWhiteSpace(clientId) || string.IsNullOrWhiteSpace(teamId) || string.IsNullOrWhiteSpace(keyId))
        {
            warnings.Add("Apple 社群登入設定無效：缺少 ClientId、TeamId 或 KeyId，已停用（Fail-Closed）。");
            return;
        }

        var keyFile = section["PrivateKeyFile"];
        string? pem;
        if (!string.IsNullOrWhiteSpace(keyFile))
        {
            try
            {
                pem = File.ReadAllText(keyFile);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
            {
                warnings.Add($"Apple 社群登入設定無效：無法讀取 PrivateKeyFile（{ex.GetType().Name}），已停用（Fail-Closed）。");
                return;
            }
        }
        else
        {
            pem = section["PrivateKey"]?.Replace("\\n", "\n", StringComparison.Ordinal);
        }

        if (!TryParseEcP256Pkcs8(pem, keyId, out var signingKey))
        {
            warnings.Add("Apple 社群登入設定無效：私鑰缺失或非合法 ECDSA P-256（PKCS#8 PEM）格式，已停用（Fail-Closed）。");
            return;
        }

        var issuerRaw = section["Issuer"];
        var issuerText = string.IsNullOrWhiteSpace(issuerRaw) ? "https://appleid.apple.com" : issuerRaw.TrimEnd('/');
        if (!Uri.TryCreate(issuerText, UriKind.Absolute, out var issuerUri)
            || (issuerUri.Scheme != Uri.UriSchemeHttps && issuerUri.Scheme != Uri.UriSchemeHttp))
        {
            warnings.Add("Apple 社群登入設定無效：Issuer 不是有效的絕對網址，已停用（Fail-Closed）。");
            return;
        }

        providers.Add(new SocialProvider(
            "apple",
            issuerUri,
            clientId.Trim(),
            string.Empty,
            TrustsEmailVerified: true,
            Apple: new AppleClientCredentials(teamId.Trim(), keyId.Trim(), signingKey!)));
    }

    private static bool TryParseEcP256Pkcs8(string? pem, string keyId, out ECDsaSecurityKey? securityKey)
    {
        securityKey = null;
        if (string.IsNullOrWhiteSpace(pem) || !pem.Contains("-----BEGIN PRIVATE KEY-----", StringComparison.Ordinal))
        {
            return false;
        }

        ECDsa? ecdsa = null;
        try
        {
            ecdsa = ECDsa.Create();
            ecdsa.ImportFromPem(pem);
            var parameters = ecdsa.ExportParameters(false);
            if (ecdsa.KeySize != 256 || parameters.Curve.Oid?.Value != ECCurve.NamedCurves.nistP256.Oid?.Value)
            {
                ecdsa.Dispose();
                return false;
            }

            securityKey = new ECDsaSecurityKey(ecdsa) { KeyId = keyId.Trim() };
            return true;
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException or NotSupportedException)
        {
            ecdsa?.Dispose();
            return false;
        }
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

                if (provider.Apple is not null)
                {
                    var registration = new OpenIddictClientRegistration
                    {
                        ProviderName = provider.Name,
                        Issuer = provider.Issuer,
                        ClientId = provider.ClientId,
                        ClientSecret = "dynamic-es256-jwt",
                        RedirectUri = new Uri(provider.CallbackPath, UriKind.Relative),
                    };
                    registration.Scopes.UnionWith(["openid", "email", "name"]);
                    options.AddRegistration(registration);
                    continue;
                }

                var oidcRegistration = new OpenIddictClientRegistration
                {
                    ProviderName = provider.Name,
                    Issuer = provider.Issuer,
                    ClientId = provider.ClientId,
                    ClientSecret = provider.ClientSecret,
                    RedirectUri = new Uri(provider.CallbackPath, UriKind.Relative),
                };
                oidcRegistration.Scopes.UnionWith(["openid", "email", "profile"]);
                options.AddRegistration(oidcRegistration);
            }

            if (catalog.Find("apple")?.Apple is not null)
            {
                options.AddEventHandler<OpenIddictClientEvents.PrepareAuthorizationRequestContext>(builder =>
                    builder.UseInlineHandler(context =>
                    {
                        if (string.Equals(context.Registration.ProviderName, "apple", StringComparison.OrdinalIgnoreCase))
                        {
                            context.Request.ResponseMode = OpenIddictConstants.ResponseModes.FormPost;
                        }
                        return ValueTask.CompletedTask;
                    }));

                options.AddEventHandler<OpenIddictClientEvents.PrepareTokenRequestContext>(builder =>
                    builder.UseScopedHandler<AppleClientSecretHandler>());
            }
        });

        services.AddScoped<AppleClientSecretHandler>();

        return services;
    }

    private sealed class AppleClientSecretHandler(TimeProvider timeProvider, SocialProviderCatalog catalog)
        : IOpenIddictClientHandler<OpenIddictClientEvents.PrepareTokenRequestContext>
    {
        public ValueTask HandleAsync(OpenIddictClientEvents.PrepareTokenRequestContext context)
        {
            if (!string.Equals(context.Registration.ProviderName, "apple", StringComparison.OrdinalIgnoreCase))
            {
                return ValueTask.CompletedTask;
            }

            var appleProvider = catalog.Find("apple");
            if (appleProvider?.Apple is not { } appleCredentials)
            {
                return ValueTask.CompletedTask;
            }

            var now = timeProvider.GetUtcNow();
            var jwt = new JwtSecurityToken(
                issuer: appleCredentials.TeamId,
                audience: appleProvider.Issuer.ToString().TrimEnd('/'),
                claims: [new System.Security.Claims.Claim("sub", appleProvider.ClientId)],
                notBefore: null,
                expires: now.UtcDateTime.AddMinutes(5),
                signingCredentials: new SigningCredentials(appleCredentials.SigningKey, SecurityAlgorithms.EcdsaSha256));
            jwt.Payload["iat"] = now.ToUnixTimeSeconds();
            context.Request.ClientId = appleProvider.ClientId;
            context.Request.ClientSecret = new JwtSecurityTokenHandler().WriteToken(jwt);
            context.ClientAuthenticationMethod = OpenIddictConstants.ClientAuthenticationMethods.ClientSecretPost;
            return ValueTask.CompletedTask;
        }
    }
}
