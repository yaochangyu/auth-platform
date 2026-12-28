using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Npgsql;

namespace DeveloperApi.Tests.Support;

// 只讓 audit_logs 的查詢失敗，驗證讀取端的 503 文案。
public class AuditReadFaultInterceptor : DbCommandInterceptor
{
    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default) =>
        command.CommandText.Contains("from audit_logs", StringComparison.Ordinal)
            ? throw new NpgsqlException("模擬稽核資料表無法讀取")
            : ValueTask.FromResult(result);
}
