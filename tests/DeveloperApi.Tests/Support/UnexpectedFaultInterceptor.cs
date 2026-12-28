using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace DeveloperApi.Tests.Support;

// 讓應用專案的查詢丟出沒有對應處理的例外，驗證 500 回應不洩漏細節。
public class UnexpectedFaultInterceptor : DbCommandInterceptor
{
    // 用 ASCII：回應的 JSON 會跳脫中文，中文訊息即使外洩也比對不到。
    public const string Message = "simulated-internal-detail";

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) =>
        command.CommandText.Contains("developer_applications", StringComparison.Ordinal)
            ? throw new InvalidOperationException(Message)
            : ValueTask.FromResult(result);
}
