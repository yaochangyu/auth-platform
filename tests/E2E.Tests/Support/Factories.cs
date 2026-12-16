extern alias admin;
extern alias developer;
extern alias identity;

using System.Net;
using admin::AdminApi.Email;
using identity::IdentityApi.OAuth;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace E2E.Tests.Support;

// 三個服務共用同一個資料庫、同一個假時鐘與同一把簽章金鑰：identity-api 簽發的 Token，
// developer-api / admin-api 以同一把公開金鑰在本行程內驗證，與正式環境的驗證規則一致，只是不經 HTTP 取 JWKS。
public static class E2EDefaults
{
    public const string Issuer = "http://localhost/";
    public const string ClientIp = "203.0.113.9";
}

public class IdentityFactory(string connectionString, string keyDirectory, TimeProvider timeProvider, IdentityApi.Tests.Support.FakeOidcProvider fakeIdp)
    : WebApplicationFactory<identity::Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:MemberApiDb", connectionString);
        builder.UseSetting("Email:Provider", "Logging");
        builder.UseSetting("Sms:Provider", "Logging");
        builder.UseSetting("Sms:DailyLimitPerIp", "100000");
        builder.UseSetting("Sms:DailyLimitPerMember", "100000");
        builder.UseSetting("Sms:GlobalDailyLimit", "100000");
        // 各情境共用資料庫、假時鐘會被推進，背景清除 Worker 會誤刪其他情境的資料。
        builder.UseSetting("LoginHistory:PurgeEnabled", "false");
        builder.UseSetting("Purge:ExpiredRecordsEnabled", "false");
        builder.UseSetting("Auth:TrustedProxies:0", E2EDefaults.ClientIp);
        builder.UseSetting("Auth:KeyDirectory", keyDirectory);
        builder.UseSetting("Auth:RequireHttps", "false");
        builder.UseSetting("Auth:Issuer", E2EDefaults.Issuer);
        // 社群登入：Google 提供者連到行程內的假 OIDC 提供者。
        builder.UseSetting("Social:Google:Enabled", "true");
        builder.UseSetting("Social:Google:ClientId", IdentityApi.Tests.Support.FakeOidcProvider.ClientId);
        builder.UseSetting("Social:Google:ClientSecret", IdentityApi.Tests.Support.FakeOidcProvider.ClientSecret);
        builder.UseSetting("Social:Google:Issuer", IdentityApi.Tests.Support.FakeOidcProvider.Issuer);
        builder.UseSetting("Auth:MemberLoginUrl", "https://member.1111.com.tw/login");
        builder.UseSetting("Auth:MemberConsentUrl", "https://member.1111.com.tw/oauth/consent");

        fakeIdp.Clock = () => timeProvider.GetUtcNow();
        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(timeProvider);
            services.AddTransient<IStartupFilter, FixedClientIpStartupFilter>();
            // 對提供者的 Discovery、JWKS、換票請求，全部改由假提供者回應。
            services.PostConfigureAll<Microsoft.Extensions.Http.HttpClientFactoryOptions>(options =>
                options.HttpMessageHandlerBuilderActions.Add(handler =>
                {
                    if (handler.Name?.StartsWith("OpenIddict.Client", StringComparison.Ordinal) == true)
                    {
                        handler.PrimaryHandler = fakeIdp;
                    }
                }));
        });
    }
}

public class DeveloperFactory(string connectionString, string keyDirectory, TimeProvider timeProvider)
    : WebApplicationFactory<developer::Program>
{
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:DeveloperApiDb", connectionString);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(timeProvider);
            services.AddJwtValidationAgainstLocalKey(keyDirectory);
        });
    }
}

public class AdminFactory(string connectionString, string keyDirectory, TimeProvider timeProvider)
    : WebApplicationFactory<admin::Program>
{
    public InMemoryReviewEmailSender EmailSender { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:AdminApiDb", connectionString);
        builder.UseSetting("Auth:TrustedProxies:0", E2EDefaults.ClientIp);

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton(timeProvider);
            services.RemoveAll<IApplicationReviewEmailSender>();
            services.AddSingleton<IApplicationReviewEmailSender>(this.EmailSender);
            services.AddTransient<IStartupFilter, FixedClientIpStartupFilter>();
            services.AddJwtValidationAgainstLocalKey(keyDirectory);
        });
    }
}

public sealed class InMemoryReviewEmailSender : IApplicationReviewEmailSender
{
    public record SentEmail(string Kind, string ToEmail, string ApplicationName, string? ClientId, string? CommentOrReason);

    public List<SentEmail> Sent { get; } = [];

    public Task SendApprovedAsync(string toEmail, string applicationName, string clientId, string? reviewComment, CancellationToken cancellationToken)
    {
        this.Sent.Add(new SentEmail("Approved", toEmail, applicationName, clientId, reviewComment));
        return Task.CompletedTask;
    }

    public Task SendRejectedAsync(string toEmail, string applicationName, string rejectionReason, CancellationToken cancellationToken)
    {
        this.Sent.Add(new SentEmail("Rejected", toEmail, applicationName, null, rejectionReason));
        return Task.CompletedTask;
    }
}

internal static class JwtExtensions
{
    public static void AddJwtValidationAgainstLocalKey(this IServiceCollection services, string keyDirectory) =>
        services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
        {
            var configuration = new OpenIdConnectConfiguration { Issuer = E2EDefaults.Issuer };
            configuration.SigningKeys.Add(KeyStore.LoadOrCreateSigningKey(keyDirectory));
            options.Authority = null;
            options.RequireHttpsMetadata = false;
            options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
        });
}

// TestServer 沒有真實的連線來源，固定為受信任的反向代理位址，限流與稽核紀錄才有客戶端 IP。
internal sealed class FixedClientIpStartupFilter : IStartupFilter
{
    public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
    {
        app.Use((context, nextMiddleware) =>
        {
            context.Connection.RemoteIpAddress = IPAddress.Parse(E2EDefaults.ClientIp);
            return nextMiddleware();
        });
        next(app);
    };
}
