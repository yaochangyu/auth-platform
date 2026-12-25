using System.Net;
using AdminApi.Email;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using Microsoft.IdentityModel.Protocols;
using Microsoft.IdentityModel.Protocols.OpenIdConnect;

namespace AdminApi.Tests.Support;

public class InMemoryApplicationReviewEmailSender : IApplicationReviewEmailSender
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

// smtpPort 有值時改用正式的 SMTP 寄信器連到本機假伺服器，否則以記憶體寄信器取代。
public class AdminApiWebApplicationFactory(string connectionString, int? smtpPort = null, int smtpTimeoutMs = 2000) : WebApplicationFactory<Program>
{
    public const string ClientIp = "203.0.113.9";

    public FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    public InMemoryApplicationReviewEmailSender EmailSender { get; } = new();

    public RecordingLoggerProvider Logs { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:AdminApiDb", connectionString);

        // 測試中的連線來源（203.0.113.9）視為受信任的反向代理。
        builder.UseSetting("Auth:TrustedProxies:0", ClientIp);

        if (smtpPort is not null)
        {
            builder.UseSetting("Email:Provider", "Smtp");
            builder.UseSetting("Smtp:Host", "127.0.0.1");
            builder.UseSetting("Smtp:Port", smtpPort.Value.ToString());
            builder.UseSetting("Smtp:TimeoutMs", smtpTimeoutMs.ToString());
        }

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(this.TimeProvider);
            if (smtpPort is null)
            {
                services.RemoveAll<IApplicationReviewEmailSender>();
                services.AddSingleton<IApplicationReviewEmailSender>(this.EmailSender);
            }

            services.AddSingleton<ILoggerProvider>(this.Logs);
            services.AddTransient<IStartupFilter, FixedClientIpStartupFilter>();

            // 以測試金鑰取代 Authority 的 OIDC Discovery / JWKS 下載，其餘驗證規則（簽章、issuer、過期）沿用正式設定。
            services.PostConfigure<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme, options =>
            {
                var configuration = new OpenIdConnectConfiguration { Issuer = TestJwtIssuer.Issuer };
                configuration.SigningKeys.Add(TestJwtIssuer.SigningKey);
                options.Authority = null;
                options.ConfigurationManager = new StaticConfigurationManager<OpenIdConnectConfiguration>(configuration);
            });
        });
    }

    // TestServer 沒有真實的連線來源，固定一個位址以驗證稽核紀錄有記下客戶端 IP。
    private sealed class FixedClientIpStartupFilter : IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((context, nextMiddleware) =>
            {
                context.Connection.RemoteIpAddress = IPAddress.Parse(ClientIp);
                return nextMiddleware();
            });
            next(app);
        };
    }
}
