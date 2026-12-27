using System.Data.Common;
using System.Net;
using AdminApi.Infrastructure;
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

namespace AdminApi.Tests.Support;

public sealed class CommandCounter : DbCommandInterceptor
{
    private int _count;

    public int Count => this._count;

    public void Reset() => this._count = 0;

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref this._count);
        return ValueTask.FromResult(result);
    }
}

// 審核交易提交完成的當下中斷請求（只觸發一次），驗證「提交後請求被中斷」。
public sealed class CommitInterceptor : DbTransactionInterceptor
{
    public Action? OnCommitted { get; set; }

    public TaskCompletionSource<bool> RequestAborted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public override async Task TransactionCommittedAsync(
        DbTransaction transaction, TransactionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        if (this.OnCommitted is not { } abort)
        {
            return;
        }

        this.OnCommitted = null;
        abort();
        try
        {
            await Task.Delay(TimeSpan.FromSeconds(5), cancellationToken);
            this.RequestAborted.TrySetResult(false);
        }
        catch (OperationCanceledException)
        {
            this.RequestAborted.TrySetResult(true);
        }
    }
}

// smtpPort 有值時把 SMTP 設定指向本機假伺服器。
public class AdminApiWebApplicationFactory(string connectionString, int? smtpPort = null, int smtpTimeoutMs = 2000) : WebApplicationFactory<Program>
{
    public const string ClientIp = "203.0.113.9";

    private static int _sequence;

    // 每個 factory 的假時間唯一（整秒加流水毫秒），用來辨認本情境寫入的 outbox 列。
    public FakeTimeProvider TimeProvider { get; } = new(
        DateTimeOffset.FromUnixTimeSeconds(DateTimeOffset.UtcNow.ToUnixTimeSeconds()).AddMilliseconds(Interlocked.Increment(ref _sequence)));

    public CommitInterceptor Commit { get; } = new();

    public CommandCounter Commands { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:AdminApiDb", connectionString);

        builder.UseSetting("Admin:DeveloperWebPublicBaseUrl", "https://developer.test");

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
            services.ConfigureDbContext<AdminApiDbContext>(options => options.AddInterceptors(this.Commit, this.Commands));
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
