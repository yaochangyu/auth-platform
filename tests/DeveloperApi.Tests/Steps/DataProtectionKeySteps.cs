using DeveloperApi.Tests.Support;
using Microsoft.AspNetCore.Hosting;
using Reqnroll;

namespace DeveloperApi.Tests.Steps;

[Binding]
public class DataProtectionKeySteps
{
    private Exception? _startupError;
    private string? _tempDirectory;

    [When("^以 \"([^\"]*)\" 環境、金鑰目錄設定為 \"([^\"]*)\" 啟動 developer-api$")]
    public void When啟動(string environment, string keyDirectory)
    {
        if (keyDirectory == "(暫存目錄)")
        {
            this._tempDirectory = Path.Combine(Path.GetTempPath(), "dp-" + Guid.NewGuid().ToString("N"));
            keyDirectory = this._tempDirectory;
        }
        else if (keyDirectory == "(空白)")
        {
            keyDirectory = "   ";
        }

        using var factory = new DeveloperApiWebApplicationFactory(TestRunHooks.ConnectionString);
        using var configured = factory.WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment(environment);
            builder.UseSetting("Auth:DataProtectionKeyDirectory", keyDirectory);
        });
        try
        {
            using var client = configured.CreateClient();
        }
        catch (Exception exception)
        {
            this._startupError = exception;
        }
    }

    [Then("^啟動應失敗，訊息提到 \"([^\"]*)\"$")]
    public void Then啟動失敗(string text)
    {
        Assert.NotNull(this._startupError);
        Assert.Contains(text, this._startupError!.ToString());
    }

    [Then("^啟動應成功$")]
    public void Then啟動成功() => Assert.True(this._startupError is null, this._startupError?.ToString());

    [AfterScenario]
    public void Cleanup()
    {
        if (this._tempDirectory is not null && Directory.Exists(this._tempDirectory))
        {
            Directory.Delete(this._tempDirectory, true);
        }
    }
}
