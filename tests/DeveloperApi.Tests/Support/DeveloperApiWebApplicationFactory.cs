using System.Net;
using DeveloperApi.Infrastructure;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace DeveloperApi.Tests.Support;

public class DeveloperApiWebApplicationFactory(string connectionString) : WebApplicationFactory<Program>
{
    public const string TrustedProxyIp = "203.0.113.9";

    // 覆寫組態值，需在伺服器啟動前設定。
    public Dictionary<string, string> Settings { get; } = [];

    // TestServer 沒有真實連線來源：預設為受信任反向代理，情境可改成不受信任來源驗證偽造標頭無效。
    public IPAddress? RemoteIp { get; set; } = IPAddress.Parse(TrustedProxyIp);

    // 讓 BDD 情境可直接推進時間驗證 Secret 過渡期結束，不需要真的等待。
    public FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    public List<IInterceptor> DbInterceptors { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:DeveloperApiDb", connectionString);
        builder.UseSetting("Auth:TrustedProxies:0", TrustedProxyIp);

        foreach (var (key, value) in this.Settings)
        {
            builder.UseSetting(key, value);
        }

        // 以測試金鑰取代 Authority 的 OIDC Discovery / JWKS 下載，其餘驗證規則（簽章、issuer、過期）沿用正式設定。
        builder.ConfigureTestServices(services =>
        {
            services.AddTransient<IStartupFilter>(_ => new FixedClientIpStartupFilter(this));
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(this.TimeProvider);
            if (this.DbInterceptors.Count > 0)
            {
                services.ConfigureDbContext<DeveloperApiDbContext>(options => options.AddInterceptors(this.DbInterceptors));
                services.ConfigureDbContext<OpenIddictStoreContext>(options => options.AddInterceptors(this.DbInterceptors));
            }

            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = TestJwtIssuer.Issuer };
                configuration.SigningKeys.Add(TestJwtIssuer.SigningKey);
                options.Authority = null;
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
        });
    }

    private sealed class FixedClientIpStartupFilter(DeveloperApiWebApplicationFactory factory) : IStartupFilter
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
