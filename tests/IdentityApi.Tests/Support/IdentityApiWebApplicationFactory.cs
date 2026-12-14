using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;

using Microsoft.AspNetCore.TestHost;

namespace IdentityApi.Tests.Support;

public class IdentityApiWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    // 讓 BDD 情境可直接推進時間，驗證 15 分鐘鎖定自動解除等時效邏輯，不需要真的等待。
    public FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    // TestServer 沒有真實的連線來源：預設連線來自受信任的反向代理（Auth:TrustedProxies），
    // 限流與登入紀錄才會採用 X-Forwarded-For；情境可改成不受信任的來源驗證偽造標頭無效。
    public const string TrustedProxyIp = "203.0.113.9";

    public TestGeoIpLookup GeoIp { get; } = new();

    public IPAddress RemoteIp { get; set; } = IPAddress.Parse(TrustedProxyIp);

    // 各情境共用資料庫與同一個假來源 IP，預設把每 IP 每日簡訊額度放寬；額度情境才調低。
    public int SmsDailyLimitPerIp { get; set; } = 100000;

    public int SmsDailyLimitPerMember { get; set; } = 100000;

    public int SmsGlobalDailyLimit { get; set; } = 100000;

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        // ponytail: 停用 appsettings 熱重載監看，測試環境不需要，且可避免大量情境併發啟動時耗盡 inotify watcher 上限
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");

        builder.UseSetting("Auth:TrustedProxies:0", TrustedProxyIp);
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
            services.RemoveAll<IdentityApi.Infrastructure.GeoIp.IGeoIpLookup>();
            services.AddSingleton<IdentityApi.Infrastructure.GeoIp.IGeoIpLookup>(this.GeoIp);
            services.AddTransient<IStartupFilter>(_ => new FixedClientIpStartupFilter(this));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(this.TimeProvider);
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
}
