using System.Collections.Concurrent;
using System.Collections.Immutable;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Microsoft.AspNetCore.TestHost;

namespace IdentityApi.Tests.Support;

public sealed record CapturedLogEntry(
    EventId Id,
    string Message,
    LogLevel Level,
    IReadOnlyList<KeyValuePair<string, object?>> Properties,
    IReadOnlyList<object> Scopes,
    Exception? Exception)
{
    public void Deconstruct(out EventId id, out string message, out LogLevel level)
    {
        id = this.Id;
        message = this.Message;
        level = this.Level;
    }

    public bool ContainsText(string needle)
    {
        if (this.Message.Contains(needle, StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (this.Exception?.ToString().Contains(needle, StringComparison.OrdinalIgnoreCase) == true)
        {
            return true;
        }

        if (this.Properties.Any(p =>
            p.Key.Contains(needle, StringComparison.OrdinalIgnoreCase)
            || (p.Value?.ToString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)))
        {
            return true;
        }

        foreach (var scope in this.Scopes)
        {
            if (scope is IEnumerable<KeyValuePair<string, object?>> scopePairs)
            {
                if (scopePairs.Any(p =>
                    p.Key.Contains(needle, StringComparison.OrdinalIgnoreCase)
                    || (p.Value?.ToString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) ?? false)))
                {
                    return true;
                }
            }
            else if (scope.ToString()?.Contains(needle, StringComparison.OrdinalIgnoreCase) == true)
            {
                return true;
            }
        }

        return false;
    }
}

public class IdentityApiWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    // 讓 BDD 情境可直接推進時間，驗證登入退避等待期滿等時效邏輯，不需要真的等待。
    public FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    // 假提供者簽發 id_token 的時間，與受測主機共用同一個可推進的時鐘。
    private void SyncIdpClock() => this.FakeIdp.Clock = () => this.TimeProvider.GetUtcNow();

    // TestServer 沒有真實的連線來源：預設連線來自受信任的反向代理（Auth:TrustedProxies），
    // 限流與登入紀錄才會採用 X-Forwarded-For；情境可改成不受信任的來源驗證偽造標頭無效。
    public const string TrustedProxyIp = "203.0.113.9";

    public TestGeoIpLookup GeoIp { get; } = new();

    // 社群登入：這些提供者在此測試伺服器中啟用，並連到 FakeIdp（需在建立 Client 之前設定）。
    public List<string> SocialProviders { get; } = [];

    // 以提供者內建的預設端點啟用（不覆寫 Issuer，不連假提供者）：只驗證設定可啟動與授權網址。
    public List<string> DefaultEndpointProviders { get; } = [];

    public FakeOidcProvider FakeIdp { get; } = new();

    public System.Security.Cryptography.ECDsa AppleSigningKey { get; } = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);

    public string ApplePrivateKeyPem => this.AppleSigningKey.ExportPkcs8PrivateKeyPem();

    public FakeFacebookProvider FakeFacebook { get; } = new();

    public IPAddress RemoteIp { get; set; } = IPAddress.Parse(TrustedProxyIp);

    // 各情境共用資料庫與同一個假來源 IP，預設把每 IP 每日簡訊額度放寬；額度情境才調低。
    public int SmsDailyLimitPerIp { get; set; } = 100000;

    public int SmsDailyLimitPerMember { get; set; } = 100000;

    public int SmsGlobalDailyLimit { get; set; } = 100000;

    // 需在 Program.cs 開頭就讀取的設定（限流等），建立 Client 前放入。
    public Dictionary<string, string> Settings { get; } = [];

    // 供韌性測試注入 EF Core 攔截器（例如模擬資料庫短暫例外）。
    public List<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> DbInterceptors { get; } = [];

    // 同上，掛在授權伺服器的 AuthServerDbContext（啟動時同步內建 Client）。
    public List<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> AuthDbInterceptors { get; } = [];

    public ConcurrentQueue<CapturedLogEntry> Logs { get; } = new();

    public bool DisableEmailDispatchWorker { get; set; }

    private int _passwordVerifications;

    // 密碼雜湊比對次數：驗證「帳號存在與否、有沒有密碼都恰好比對一次」，不必量時間。
    public int PasswordVerifications => this._passwordVerifications;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // 各 Feature 共用資料庫或各自起測試伺服器時預設停用定期比對，僅比對情境於 Settings 開啟。
        builder.UseSetting("Ldap:ReconciliationEnabled", "false");

        foreach (var (key, value) in this.Settings)
        {
            builder.UseSetting(key, value);
        }

        builder.ConfigureLogging(logging => logging.AddProvider(new CapturingLoggerProvider(this.Logs)));
        // ponytail: 停用 appsettings 熱重載監看，測試環境不需要，且可避免大量情境併發啟動時耗盡 inotify watcher 上限
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");

        this.SyncIdpClock();
        builder.UseSetting("Auth:TrustedProxies:0", TrustedProxyIp);
        // 社群登入的註冊在 Program.cs 啟動時就讀設定，必須用 UseSetting（ConfigureAppConfiguration 來不及）。
        // TestServer 是 http：OpenIddict Client 的傳輸安全要求隨 Auth:RequireHttps 一併放寬。
        if (this.SocialProviders.Count + this.DefaultEndpointProviders.Count > 0
            || this.Settings.Keys.Any(key => key.StartsWith("Social:", StringComparison.OrdinalIgnoreCase)))
        {
            builder.UseSetting("Auth:RequireHttps", "false");
        }

        foreach (var name in this.DefaultEndpointProviders)
        {
            this.ApplyProviderDefaults(builder, name, overrideIssuer: false);
        }

        foreach (var name in this.SocialProviders)
        {
            this.ApplyProviderDefaults(builder, name, overrideIssuer: true);
        }

        // 允許測試以 Settings 覆寫個別欄位（例如 Fail-Closed 測試缺少必要欄位或無效私鑰）。
        foreach (var (key, value) in this.Settings)
        {
            builder.UseSetting(key, value);
        }

        // 各 Feature 共用資料庫、假時鐘各自推進，清除 Worker 會誤刪別人的資料；清除情境手動啟動 Worker。
        builder.UseSetting("LoginHistory:PurgeEnabled", "false");
        builder.UseSetting("Purge:ExpiredRecordsEnabled", "false");
        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ConnectionStrings:MemberApiDb"] = connectionString,
                ["Email:Provider"] = "Logging",
                ["Sms:Provider"] = "Logging",
                ["Sms:DailyLimitPerIp"] = this.SmsDailyLimitPerIp.ToString(),
                ["Sms:DailyLimitPerMember"] = this.SmsDailyLimitPerMember.ToString(),
                ["Sms:GlobalDailyLimit"] = this.SmsGlobalDailyLimit.ToString(),
            });
        });

        builder.ConfigureTestServices(services =>
        {
            services.AddScoped<Microsoft.AspNetCore.Identity.IPasswordHasher<IdentityApi.Entities.Member>>(_ => new CountingPasswordHasher(this));
            services.RemoveAll<IdentityApi.Infrastructure.GeoIp.IGeoIpLookup>();
            services.AddSingleton<IdentityApi.Infrastructure.GeoIp.IGeoIpLookup>(this.GeoIp);
            services.AddTransient<IStartupFilter>(_ => new FixedClientIpStartupFilter(this));
            // 社群登入對提供者的 Discovery、JWKS、換票請求，全部改由行程內的假提供者回應。
            // OpenIddict 依提供者建立具名 HttpClient（名稱前綴為其組件名），一律換成假提供者。
            services.PostConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(handler =>
                {
                    if (handler.Name?.StartsWith("OpenIddict.Client", StringComparison.Ordinal) == true)
                    {
                        handler.PrimaryHandler = new RoutingProviderHandler(this.FakeIdp, this.FakeFacebook);
                    }
                }));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(this.TimeProvider);
            if (this.DisableEmailDispatchWorker)
            {
                var workerDescriptor = services.FirstOrDefault(d =>
                    d.ServiceType == typeof(IHostedService)
                    && d.ImplementationType == typeof(IdentityApi.Workers.EmailDispatchWorker));
                if (workerDescriptor is not null)
                {
                    services.Remove(workerDescriptor);
                }
            }
            if (this.DbInterceptors.Count > 0)
            {
                services.AddSingleton<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<IdentityApi.Infrastructure.Persistence.IdentityApiDbContext>>(
                    new InterceptorDbContextOptionsConfiguration<IdentityApi.Infrastructure.Persistence.IdentityApiDbContext>(this.DbInterceptors));
            }
            if (this.AuthDbInterceptors.Count > 0)
            {
                services.AddSingleton<Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<IdentityApi.OAuth.AuthServerDbContext>>(
                    new InterceptorDbContextOptionsConfiguration<IdentityApi.OAuth.AuthServerDbContext>(this.AuthDbInterceptors));
            }
            services.PostConfigure<Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerOptions>(
                Microsoft.AspNetCore.Authentication.JwtBearer.JwtBearerDefaults.AuthenticationScheme,
                options =>
                {
                    var configuration = new Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration
                    {
                        Issuer = TestJwtIssuer.Issuer,
                    };
                    configuration.SigningKeys.Add(TestJwtIssuer.SigningKey);
                    options.Authority = null;
                    options.RequireHttpsMetadata = false;
                    options.ConfigurationManager = new Microsoft.IdentityModel.Protocols.StaticConfigurationManager<Microsoft.IdentityModel.Protocols.OpenIdConnect.OpenIdConnectConfiguration>(configuration);
                });
        });
    }

    private void ApplyProviderDefaults(IWebHostBuilder builder, string name, bool overrideIssuer)
    {
        var section = $"Social:{char.ToUpperInvariant(name[0])}{name[1..]}";
        builder.UseSetting($"{section}:Enabled", "true");
        if (string.Equals(name, "apple", StringComparison.OrdinalIgnoreCase))
        {
            this.FakeIdp.ExpectedApplePublicKey = this.AppleSigningKey;
            builder.UseSetting($"{section}:ClientId", FakeOidcProvider.AppleClientId);
            builder.UseSetting($"{section}:TeamId", FakeOidcProvider.AppleTeamId);
            builder.UseSetting($"{section}:KeyId", FakeOidcProvider.AppleKeyId);
            builder.UseSetting($"{section}:PrivateKey", this.ApplePrivateKeyPem);
            if (overrideIssuer)
            {
                builder.UseSetting($"{section}:Issuer", FakeOidcProvider.Issuer);
            }
            return;
        }

        var isFacebook = string.Equals(name, "facebook", StringComparison.OrdinalIgnoreCase);
        if (!this.Settings.ContainsKey($"{section}:ClientId"))
        {
            builder.UseSetting($"{section}:ClientId", isFacebook ? FakeFacebookProvider.ClientId : FakeOidcProvider.ClientId);
        }
        if (!this.Settings.ContainsKey($"{section}:ClientSecret"))
        {
            builder.UseSetting($"{section}:ClientSecret", isFacebook ? FakeFacebookProvider.ClientSecret : FakeOidcProvider.ClientSecret);
        }
        if (overrideIssuer && !this.Settings.ContainsKey($"{section}:Issuer"))
        {
            builder.UseSetting($"{section}:Issuer", isFacebook ? FakeFacebookProvider.Issuer : FakeOidcProvider.Issuer);
        }
    }

    private sealed class CountingPasswordHasher(IdentityApiWebApplicationFactory factory)
        : Microsoft.AspNetCore.Identity.PasswordHasher<IdentityApi.Entities.Member>,
            Microsoft.AspNetCore.Identity.IPasswordHasher<IdentityApi.Entities.Member>
    {
        Microsoft.AspNetCore.Identity.PasswordVerificationResult Microsoft.AspNetCore.Identity.IPasswordHasher<IdentityApi.Entities.Member>.VerifyHashedPassword(
            IdentityApi.Entities.Member user, string hashedPassword, string providedPassword)
        {
            Interlocked.Increment(ref factory._passwordVerifications);
            return this.VerifyHashedPassword(user, hashedPassword, providedPassword);
        }
    }

    private sealed class CapturingLoggerProvider(ConcurrentQueue<CapturedLogEntry> logs) : ILoggerProvider, ILogger
    {
        private static readonly AsyncLocal<ImmutableStack<object>?> CurrentScopes = new();

        public ILogger CreateLogger(string categoryName) => this;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull
        {
            var previous = CurrentScopes.Value;
            CurrentScopes.Value = (previous ?? ImmutableStack<object>.Empty).Push(state);
            return new ScopeGuard(previous);
        }

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            var properties = state is IEnumerable<KeyValuePair<string, object?>> pairs
                ? pairs.ToArray()
                : [];
            var scopes = CurrentScopes.Value is { IsEmpty: false } stack
                ? stack.Reverse().ToArray()
                : [];
            logs.Enqueue(new CapturedLogEntry(eventId, formatter(state, exception), logLevel, properties, scopes, exception));
        }

        public void Dispose()
        {
        }

        private sealed class ScopeGuard(ImmutableStack<object>? previous) : IDisposable
        {
            public void Dispose() => CurrentScopes.Value = previous;
        }
    }

    private sealed class FixedClientIpStartupFilter(IdentityApiWebApplicationFactory factory) : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = factory.RemoteIp;
                return nextMiddleware();
            });
            next(app);
        };
    }

    private sealed class InterceptorDbContextOptionsConfiguration<TContext>(IEnumerable<Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor> interceptors)
        : Microsoft.EntityFrameworkCore.Infrastructure.IDbContextOptionsConfiguration<TContext>
        where TContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public void Configure(IServiceProvider serviceProvider, Microsoft.EntityFrameworkCore.DbContextOptionsBuilder optionsBuilder) =>
            optionsBuilder.AddInterceptors(interceptors);
    }

    private sealed class RoutingProviderHandler(FakeOidcProvider oidc, FakeFacebookProvider facebook) : HttpMessageHandler
    {
        private readonly HttpMessageInvoker _oidcInvoker = new(oidc, disposeHandler: false);
        private readonly HttpMessageInvoker _facebookInvoker = new(facebook, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var invoker = string.Equals(request.RequestUri?.Host, "fake-facebook.test", StringComparison.OrdinalIgnoreCase)
                ? this._facebookInvoker
                : this._oidcInvoker;
            return invoker.SendAsync(request, cancellationToken);
        }
    }
}
