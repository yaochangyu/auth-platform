extern alias admin;
extern alias developer;

using System.Reflection;
using System.Text.Json;
using admin::AdminApi.Infrastructure;
using AuthShared;
using developer::DeveloperApi.Infrastructure;
using IdentityApi.Entities;
using IdentityApi.Infrastructure.Persistence;
using IdentityApi.OAuth;
using IdentityApi.Tests.Support;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

// #201：第三方會員資料欄位授權資料模型、Migration 與存量應用遷移整合測試。
[Binding]
public class FieldConsentSchemaMigrationSteps
{
    private static readonly string[] ExpectedFieldCodes =
    [
        "nickname",
        "email",
        "birthday",
        "education",
        "job_title",
        "address",
        "phone_number",
    ];

    private readonly List<(string DbName, string ConnectionString)> _databases = [];
    private readonly Dictionary<string, Guid> _memberIds = [];
    private readonly Dictionary<string, string> _oauthAppIds = [];
    private readonly Dictionary<string, Guid> _devAppIds = [];
    private string? _connectionString;

    [AfterScenario("field-consent-migration")]
    public async Task 清理測試資料庫()
    {
        foreach (var (dbName, cs) in this._databases)
        {
            await using (var connection = new NpgsqlConnection(cs))
            {
                NpgsqlConnection.ClearPool(connection);
            }

            await FirstAdminSetupSteps.ExecuteAsync(
                TestRunHooks.ConnectionString,
                $"drop database if exists {dbName} with (force)");
        }

        this._databases.Clear();
    }

    [Then("AuthShared 應定義完整的 7 個可申請會員資料欄位代碼")]
    public void ThenAuthShared定義欄位代碼()
    {
        var assembly = typeof(ApplicationStatus).Assembly;
        var candidateTypes = assembly.GetExportedTypes()
            .Where(t => (t.Name.Contains("Field", StringComparison.Ordinal) || t.Name.Contains("Consent", StringComparison.Ordinal))
                && t != typeof(ClientProperties)
                && t != typeof(ApplicationStatus))
            .ToList();

        Assert.True(candidateTypes.Count > 0, "預期 AuthShared 應定義可申請會員資料欄位的公開型別（名稱含 Field 或 Consent），但未找到任何型別。");

        var collectedValues = new HashSet<string>(StringComparer.Ordinal);
        foreach (var type in candidateTypes)
        {
            foreach (var field in type.GetFields(BindingFlags.Public | BindingFlags.Static | BindingFlags.FlattenHierarchy))
            {
                if (field.FieldType == typeof(string) && field.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    collectedValues.Add(value);
                }
                else if (field.GetValue(null) is IEnumerable<string> items)
                {
                    foreach (var item in items)
                    {
                        collectedValues.Add(item);
                    }
                }
            }

            foreach (var prop in type.GetProperties(BindingFlags.Public | BindingFlags.Static))
            {
                if (prop.PropertyType == typeof(string) && prop.GetValue(null) is string value && !string.IsNullOrWhiteSpace(value))
                {
                    collectedValues.Add(value);
                }
                else if (prop.GetValue(null) is IEnumerable<string> items)
                {
                    foreach (var item in items)
                    {
                        collectedValues.Add(item);
                    }
                }
            }
        }

        foreach (var expected in ExpectedFieldCodes)
        {
            Assert.Contains(expected, collectedValues);
        }
    }

    [Given("一個全新的空白資料庫")]
    [Given("另一個全新的空白資料庫")]
    public async Task Given空白資料庫()
    {
        var dbName = $"field_consent_{Guid.NewGuid():N}";
        await FirstAdminSetupSteps.ExecuteAsync(TestRunHooks.ConnectionString, $"create database {dbName}");
        var cs = new NpgsqlConnectionStringBuilder(TestRunHooks.ConnectionString) { Database = dbName }.ConnectionString;
        this._databases.Add((dbName, cs));
        this._connectionString = cs;
    }

    [Given("資料庫停在欄位授權功能之前的版本")]
    public async Task Given舊版資料庫()
    {
        await this.Given空白資料庫();

        await using var identity = this.Identity();
        await identity.GetService<IMigrator>().MigrateAsync("20261226030522_AddOutboxFromName");

        await using var oauth = this.AuthServer();
        await oauth.GetService<IMigrator>().MigrateAsync("20260929132628_InitialOpenIddict");

        await using var adminDb = this.Admin();
        await adminDb.GetService<IMigrator>().MigrateAsync("20260929172216_InitialCreate");

        await using var devDb = this.Developer();
        await devDb.GetService<IMigrator>().MigrateAsync("20261213120000_AddApplicationReviewFields");
    }

    [Given("舊版資料庫已有會員 {string}")]
    public async Task Given舊版會員(string email)
    {
        var id = Guid.NewGuid();
        this._memberIds[email] = id;
        await FirstAdminSetupSteps.ExecuteAsync(
            this._connectionString!,
            $"insert into members (id, security_stamp, email, display_name, created_at, status, role) "
            + $"values ('{id}', 'stamp', '{email}', '測試會員', now(), {(int)MemberStatus.Active}, 'member')");
    }

    [Given("舊版資料庫已有下列應用程式與 OAuth Client")]
    public async Task Given舊版應用程式(Table table)
    {
        var ownerId = Guid.NewGuid();
        foreach (var row in table.Rows)
        {
            var clientId = row["ClientId"];
            var status = (int)Enum.Parse<ApplicationStatus>(row["專案狀態"]);
            var consentType = row["ConsentType"];
            var scopes = row["Scopes"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var permissions = JsonSerializer.Serialize(
                new[] { "ept:authorization", "ept:token", "gt:authorization_code", "rst:code" }
                    .Concat(scopes.Select(s => $"scp:{s}")));

            var oauthAppId = Guid.NewGuid().ToString();
            this._oauthAppIds[clientId] = oauthAppId;

            await using var conn = new NpgsqlConnection(this._connectionString);
            await conn.OpenAsync();

            await using (var cmd = new NpgsqlCommand(
                "insert into openiddict_applications (id, client_id, display_name, consent_type, client_type, permissions) "
                + "values (@id, @clientId, @name, @consentType, 'public', @permissions)",
                conn))
            {
                cmd.Parameters.AddWithValue("id", oauthAppId);
                cmd.Parameters.AddWithValue("clientId", clientId);
                cmd.Parameters.AddWithValue("name", clientId);
                cmd.Parameters.AddWithValue("consentType", consentType);
                cmd.Parameters.AddWithValue("permissions", permissions);
                await cmd.ExecuteNonQueryAsync();
            }

            // 第一方內建 Client 不一定有 developer_applications 紀錄；其餘第三方應用皆有 developer_applications。
            if (consentType != "implicit")
            {
                var devAppId = Guid.NewGuid();
                this._devAppIds[clientId] = devAppId;
                await using var devCmd = new NpgsqlCommand(
                    "insert into developer_applications (id, owner_member_id, client_id, name, description, contact_email, purpose, status, created_at, updated_at) "
                    + "values (@id, @ownerId, @clientId, @name, 'desc', 'dev@example.com', 'purpose', @status, now(), now())",
                    conn);
                devCmd.Parameters.AddWithValue("id", devAppId);
                devCmd.Parameters.AddWithValue("ownerId", ownerId);
                devCmd.Parameters.AddWithValue("clientId", clientId);
                devCmd.Parameters.AddWithValue("name", clientId);
                devCmd.Parameters.AddWithValue("status", status);
                await devCmd.ExecuteNonQueryAsync();
            }
        }
    }

    [Given("會員 {string} 在舊版資料庫已有下列 OAuth 授權紀錄")]
    public async Task Given舊版授權紀錄(string email, Table table)
    {
        var subject = this._memberIds[email].ToString();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();

        foreach (var row in table.Rows)
        {
            var clientId = row["ClientId"];
            var oauthAppId = this._oauthAppIds[clientId];
            var scopes = JsonSerializer.Serialize(
                row["Scopes"].Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            await using var cmd = new NpgsqlCommand(
                "insert into openiddict_authorizations (id, application_id, creation_date, scopes, status, subject, type) "
                + "values (@id, @appId, now(), @scopes, @status, @subject, @type)",
                conn);
            cmd.Parameters.AddWithValue("id", Guid.NewGuid().ToString());
            cmd.Parameters.AddWithValue("appId", oauthAppId);
            cmd.Parameters.AddWithValue("scopes", scopes);
            cmd.Parameters.AddWithValue("status", row["Status"]);
            cmd.Parameters.AddWithValue("subject", subject);
            cmd.Parameters.AddWithValue("type", row["Type"]);
            await cmd.ExecuteNonQueryAsync();
        }
    }

    [When("依序套用 IdentityApi、AuthServer、AdminApi 與 DeveloperApi 的最新 EF Core Migration")]
    [When("升級套用欄位授權功能的資料庫 Migration")]
    [When("再次執行所有 DbContext 的 Migration")]
    public async Task When套用所有Migration()
    {
        await using var identity = this.Identity();
        await identity.Database.MigrateAsync();

        await using var oauth = this.AuthServer();
        await oauth.Database.MigrateAsync();

        await using var adminDb = this.Admin();
        await adminDb.Database.MigrateAsync();

        await using var devDb = this.Developer();
        await devDb.Database.MigrateAsync();
    }

    [When("單獨套用 DeveloperApi 的最新 EF Core Migration")]
    public async Task When單獨套用DeveloperApi()
    {
        await using var devDb = this.Developer();
        await devDb.Database.MigrateAsync();
    }

    [When("單獨套用 IdentityApi 的最新 EF Core Migration")]
    public async Task When單獨套用IdentityApi()
    {
        await using var identity = this.Identity();
        await identity.Database.MigrateAsync();
    }

    [Then("所有 DbContext 皆應無待套用之 Migration")]
    public async Task Then無待套用Migration()
    {
        await using var identity = this.Identity();
        Assert.Empty(await identity.Database.GetPendingMigrationsAsync());

        await using var oauth = this.AuthServer();
        Assert.Empty(await oauth.Database.GetPendingMigrationsAsync());

        await using var adminDb = this.Admin();
        Assert.Empty(await adminDb.Database.GetPendingMigrationsAsync());

        await using var devDb = this.Developer();
        Assert.Empty(await devDb.Database.GetPendingMigrationsAsync());
    }

    [Then("資料庫應存在資料表 {string} 且包含欄位 {string}")]
    [Then("資料表 {string} 應包含待審欄位變更欄位 {string}")]
    public async Task Then資料表應包含欄位(string tableName, string columnsCsv)
    {
        var tableExists = await this.TableExistsAsync(tableName);
        Assert.True(tableExists, $"預期資料表 \"{tableName}\" 應已由 Migration 建立，但資料庫中不存在。");

        var actualColumns = await this.GetTableColumnsAsync(tableName);
        foreach (var expectedColumn in columnsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Assert.Contains(expectedColumn, actualColumns);
        }
    }

    [Then("應用程式 {string} 的生效中授權欄位應僅包含 {string}，皆為選填且具預設使用目的")]
    public async Task Then應用程式生效欄位應為(string clientId, string expectedCsv)
    {
        Assert.True(
            await this.TableExistsAsync("developer_application_field_consents"),
            "預期資料表 \"developer_application_field_consents\" 應已建立，但資料庫中不存在。");

        var expectedFields = expectedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order().ToList();
        var rows = await this.GetApprovedAppFieldConsentsAsync(clientId);

        Assert.Equal(expectedFields, rows.Select(r => r.Field).Order().ToList());
        foreach (var row in rows)
        {
            Assert.False(row.Required, $"存量遷移欄位 {row.Field} 應預設為選填 (required = false)。");
            Assert.False(string.IsNullOrWhiteSpace(row.Purpose), $"存量遷移欄位 {row.Field} 應帶入非空白預設使用目的。");
        }
    }

    [Then("應用程式 {string} 的生效中授權欄位應為空")]
    public async Task Then應用程式生效欄位為空(string clientId)
    {
        Assert.True(
            await this.TableExistsAsync("developer_application_field_consents"),
            "預期資料表 \"developer_application_field_consents\" 應已建立，但資料庫中不存在。");

        var rows = await this.GetApprovedAppFieldConsentsAsync(clientId);
        Assert.Empty(rows);
    }

    [Then("上述所有應用程式皆不應具有 {string} 的授權欄位")]
    public async Task Then不應包含欄位(string forbiddenCsv)
    {
        Assert.True(
            await this.TableExistsAsync("developer_application_field_consents"),
            "預期資料表 \"developer_application_field_consents\" 應已建立，但資料庫中不存在。");

        var forbidden = forbiddenCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).ToHashSet(StringComparer.Ordinal);
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select distinct field from developer_application_field_consents", conn);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            var field = reader.GetString(0);
            Assert.DoesNotContain(field, forbidden);
        }
    }

    [Then("會員 {string} 對應用程式 {string} 應有生效中的同意欄位 {string}，且皆為選填並具預設使用目的")]
    public async Task Then會員生效同意欄位應為(string email, string clientId, string expectedCsv)
    {
        Assert.True(
            await this.TableExistsAsync("member_field_consents"),
            "預期資料表 \"member_field_consents\" 應已建立，但資料庫中不存在。");

        var memberId = this._memberIds[email];
        var expected = expectedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order().ToList();
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);

        Assert.Equal(expected, rows.Select(r => r.Field).Order().ToList());
        foreach (var row in rows)
        {
            Assert.False(row.Required);
            Assert.False(string.IsNullOrWhiteSpace(row.Purpose));
            Assert.NotNull(row.ConsentedAt);
        }
    }

    [Then("會員 {string} 對應用程式 {string} 的生效中同意欄位應為空")]
    [Then("會員 {string} 對應用程式 {string} 的同意欄位應為空")]
    public async Task Then會員同意欄位為空(string email, string clientId)
    {
        Assert.True(
            await this.TableExistsAsync("member_field_consents"),
            "預期資料表 \"member_field_consents\" 應已建立，但資料庫中不存在。");

        var memberId = this._memberIds[email];
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);
        Assert.Empty(rows);
    }

    [Then("會員 {string} 對應用程式 {string} 的同意欄位筆數仍應為 {int}")]
    public async Task Then會員同意欄位筆數(string email, string clientId, int expectedCount)
    {
        Assert.True(
            await this.TableExistsAsync("member_field_consents"),
            "預期資料表 \"member_field_consents\" 應已建立，但資料庫中不存在。");

        var memberId = this._memberIds[email];
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);
        Assert.Equal(expectedCount, rows.Count);
    }

    private async Task<bool> TableExistsAsync(string tableName)
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select to_regclass(@name) is not null", conn);
        cmd.Parameters.AddWithValue("name", tableName);
        return (bool)(await cmd.ExecuteScalarAsync())!;
    }

    private async Task<HashSet<string>> GetTableColumnsAsync(string tableName)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select column_name from information_schema.columns where table_schema = 'public' and table_name = @table",
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private async Task<List<(string Field, bool Required, string Purpose)>> GetApprovedAppFieldConsentsAsync(string clientId)
    {
        var result = new List<(string, bool, string)>();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            select fc.field, fc.required, fc.purpose
            from developer_application_field_consents fc
            inner join developer_applications da on da.id = fc.application_id
            where da.client_id = @clientId and fc.stage = 'approved'
            """,
            conn);
        cmd.Parameters.AddWithValue("clientId", clientId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add((reader.GetString(0), reader.GetBoolean(1), reader.GetString(2)));
        }

        return result;
    }

    private async Task<List<(string Field, bool Required, string Purpose, DateTimeOffset? ConsentedAt)>> GetActiveMemberFieldConsentsAsync(Guid memberId, string clientId)
    {
        var result = new List<(string, bool, string, DateTimeOffset?)>();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            select field, required, purpose, consented_at
            from member_field_consents
            where member_id = @memberId and client_id = @clientId and revoked_at is null
            """,
            conn);
        cmd.Parameters.AddWithValue("memberId", memberId);
        cmd.Parameters.AddWithValue("clientId", clientId);
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
        {
            result.Add((
                reader.GetString(0),
                reader.GetBoolean(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetFieldValue<DateTimeOffset>(3)));
        }

        return result;
    }

    private IdentityApiDbContext Identity() => new(new DbContextOptionsBuilder<IdentityApiDbContext>()
        .UseNpgsql(this._connectionString)
        .UseSnakeCaseNamingConvention()
        .Options);

    private AuthServerDbContext AuthServer() => new(new DbContextOptionsBuilder<AuthServerDbContext>()
        .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(AuthServerDbContext.MigrationsHistoryTable))
        .UseSnakeCaseNamingConvention()
        .UseOpenIddict()
        .Options);

    private AdminApiDbContext Admin() => new(new DbContextOptionsBuilder<AdminApiDbContext>()
        .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(AdminApiDbContext.MigrationsHistoryTable))
        .UseSnakeCaseNamingConvention()
        .UseOpenIddict()
        .Options);

    private DeveloperApiDbContext Developer() => new(new DbContextOptionsBuilder<DeveloperApiDbContext>()
        .UseNpgsql(this._connectionString, npgsql => npgsql.MigrationsHistoryTable(DeveloperApiDbContext.MigrationsHistoryTable))
        .UseSnakeCaseNamingConvention()
        .Options);
}
