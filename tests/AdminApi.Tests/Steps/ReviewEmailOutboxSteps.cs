using System.Diagnostics;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using AdminApi.Entities;
using AdminApi.Infrastructure;
using AdminApi.Tests.Support;
using AuthShared;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using Reqnroll;

namespace AdminApi.Tests.Steps;

[Binding]
public class ReviewEmailOutboxSteps(AdminApiTestBase testBase, ScenarioContext scenario)
{
    private readonly Stopwatch _request = new();
    private FakeSmtpServer? _smtpServer;
    private string? _dropTrigger;

    [Given("初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器接受連線後完全不回應")]
    public void Given靜默的Smtp伺服器()
    {
        this._smtpServer = new FakeSmtpServer(silent: true);
        // SMTP 逾時刻意遠大於回應時限：同步寄信一定超時。
        testBase.Start(this._smtpServer.Port, smtpTimeoutMs: 15_000);
    }

    [BeforeStep]
    public void 開始計時()
    {
        if (scenario.StepContext.StepInfo.StepDefinitionType == Reqnroll.Bindings.StepDefinitionType.When)
        {
            this._request.Restart();
        }
    }

    [AfterStep]
    public void 停止計時()
    {
        if (scenario.StepContext.StepInfo.StepDefinitionType == Reqnroll.Bindings.StepDefinitionType.When)
        {
            this._request.Stop();
        }
    }

    [Then("審核請求應在 (\\d+) 秒內回應")]
    public void Then應在時限內回應(int seconds) =>
        Assert.True(this._request.Elapsed < TimeSpan.FromSeconds(seconds), $"實際耗時 {this._request.Elapsed}");

    [Then("SMTP 伺服器不應收到任何連線")]
    public void Then沒有Smtp連線() => Assert.Equal(0, this._smtpServer!.ConnectionCount);

    [When("管理員 \"([^\"]*)\" 核准專案 \"([^\"]*)\"，審核提交後立即中斷請求")]
    public async Task When核准後中斷(string admin, string project)
    {
        var id = testBase.Applications[project].Id;
        using var request = new HttpRequestMessage(HttpMethod.Put, $"/api/v1/admin/applications/{id}/status")
        {
            Content = JsonContent.Create(new { status = "Active", reason = "資料齊全" }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", testBase.AdminToken(admin));
        using var abort = new CancellationTokenSource();
        var sending = testBase.Client.SendAsync(request, abort.Token);

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await using var scope = testBase.Factory.Services.CreateAsyncScope();
        var dbContext = scope.ServiceProvider.GetRequiredService<AdminApiDbContext>();
        while (!await dbContext.Applications.AsNoTracking().AnyAsync(item => item.Id == id && item.Status == ApplicationStatus.Active, timeout.Token))
        {
            await Task.Delay(50, timeout.Token);
        }

        await abort.CancelAsync();
        try
        {
            (await sending).Dispose();
        }
        catch (OperationCanceledException)
        {
        }
    }

    [Then("outbox 應有 (\\d+) 封待寄信給 \"([^\"]*)\"")]
    public void Then待寄信(int count, string toEmail)
    {
        var messages = testBase.OutboxMessages();
        Assert.Equal(count, messages.Count);
        Assert.All(messages, message =>
        {
            Assert.Equal(toEmail, message.ToEmail);
            Assert.Null(message.ProcessedAt);
        });
    }

    [Given("資料庫拒絕寫入主旨含 \"([^\"]*)\" 的 outbox 訊息")]
    public Task Given拒絕寫入Outbox(string marker) => this.RejectInsertAsync("outbox_messages", $"NEW.subject LIKE '%{marker}%'");

    [Given("資料庫拒絕寫入專案 \"([^\"]*)\" 的稽核紀錄")]
    public Task Given拒絕寫入稽核(string project) =>
        this.RejectInsertAsync("audit_logs", $"NEW.target_id = '{testBase.Applications[project].Id}'");

    [AfterScenario]
    public async Task 清除()
    {
        this._smtpServer?.Dispose();
        if (this._dropTrigger is not null)
        {
            await ExecuteAsync(this._dropTrigger);
        }
    }

    // 資料庫由平行情境共用：觸發器只擋本情境的列，名稱唯一，情境結束即移除。
    private async Task RejectInsertAsync(string table, string condition)
    {
        var name = $"reject_{Guid.NewGuid():N}";
        await ExecuteAsync($"""
            CREATE FUNCTION {name}() RETURNS trigger LANGUAGE plpgsql AS $$ BEGIN RAISE EXCEPTION 'rejected by test'; END $$;
            CREATE TRIGGER {name} BEFORE INSERT ON {table} FOR EACH ROW WHEN ({condition}) EXECUTE FUNCTION {name}();
            """);
        this._dropTrigger = $"DROP TRIGGER {name} ON {table}; DROP FUNCTION {name}();";
    }

    private static async Task ExecuteAsync(string sql)
    {
        await using var connection = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await command.ExecuteNonQueryAsync();
    }
}
