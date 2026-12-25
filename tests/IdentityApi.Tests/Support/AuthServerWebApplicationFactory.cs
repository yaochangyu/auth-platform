using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Time.Testing;
using OpenIddict.Abstractions;
using OpenIddict.Server;

namespace IdentityApi.Tests.Support;

public class AuthServerWebApplicationFactory(string connectionString, string keyDirectory) : WebApplicationFactory<Program>
{
    // 讓 BDD 情境可直接推進時間驗證 Consent Ticket 5 分鐘過期，不需要真的等待。
    public FakeTimeProvider TimeProvider { get; } = new(DateTimeOffset.UtcNow);

    // 模擬升版前簽發的 Token：開啟時，簽發前移除 sid（Token 仍是授權伺服器真正簽發、有資料庫紀錄的）。
    public bool StripSessionClaim { get; set; }

    public Dictionary<string, string> Settings { get; } = [];

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        foreach (var (key, value) in this.Settings)
        {
            builder.UseSetting(key, value);
        }
        builder.UseSetting("hostBuilder:reloadConfigOnChange", "false");
        builder.UseSetting("ConnectionStrings:MemberApiDb", connectionString);
        builder.UseSetting("Email:Provider", "Logging");
        builder.UseSetting("Sms:Provider", "Logging");
        // 與 IdentityApiWebApplicationFactory 相同：共用資料庫，背景清除 Worker 會被假時鐘推進後誤刪其他情境的資料。
        builder.UseSetting("LoginHistory:PurgeEnabled", "false");
        builder.UseSetting("Purge:ExpiredRecordsEnabled", "false");
        builder.UseSetting("Auth:KeyDirectory", keyDirectory);
        builder.UseSetting("Auth:RequireHttps", "false");
        // 與正式環境一致：Issuer 明確設定，會員中心 API 的 Bearer 驗證用本行程簽章金鑰與此 Issuer，不經 HTTP Discovery。
        // 刻意不帶結尾斜線（docker compose 的寫法）：OpenIddict 簽出的 iss 會帶斜線，兩邊必須仍對得起來（#111）。
        builder.UseSetting("Auth:Issuer", "http://localhost");
        builder.UseSetting("Auth:DemoClientSecret", "demo-secret-for-tests");
        builder.UseSetting("Auth:MemberLoginUrl", "https://member.1111.com.tw/login");
        builder.UseSetting("Auth:MemberConsentUrl", "https://member.1111.com.tw/oauth/consent");
        builder.UseSetting("Auth:MemberPasswordExpiredUrl", "https://member.1111.com.tw/password-expired");

        builder.ConfigureServices(services =>
        {
            services.RemoveAll<TimeProvider>();
            services.AddSingleton<TimeProvider>(this.TimeProvider);
            services.AddOpenIddict().AddServer(server => server.AddEventHandler<OpenIddictServerEvents.ProcessSignInContext>(handler =>
                handler.UseInlineHandler(context =>
                {
                    if (this.StripSessionClaim)
                    {
                        context.Principal!.RemoveClaims("sid");
                    }

                    return default;
                }).SetOrder(int.MinValue + 100_000)));
        });
    }
}
