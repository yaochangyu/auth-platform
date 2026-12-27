extern alias admin;
extern alias developer;

using System.Text.Json;
using admin::AdminApi.Infrastructure;
using AuthShared;
using developer::DeveloperApi.Entities;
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
        "address",
        "birthday",
        "education",
        "email",
        "job_title",
        "nickname",
        "phone_number",
    ];

    private readonly List<(string DbName, string ConnectionString)> _databases = [];
    private readonly Dictionary<string, Guid> _memberIds = [];
    private readonly Dictionary<string, string> _oauthAppIds = [];
    private readonly Dictionary<(string Email, string ClientId), string> _authorizationIds = [];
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

    [Then("AuthShared.MemberConsentFields.All 應精確包含這 7 個可申請會員資料欄位代碼")]
    public void ThenAuthShared定義欄位代碼()
    {
        var actual = MemberConsentFields.All.OrderBy(x => x, StringComparer.Ordinal).ToList();
        Assert.Equal(ExpectedFieldCodes, actual);
    }

    [Given("一個全新的空白資料庫")]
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
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "insert into members (id, security_stamp, email, display_name, created_at, status, role) "
            + "values (@id, 'stamp', @email, '測試會員', now(), @status, 'member')",
            conn);
        cmd.Parameters.AddWithValue("id", id);
        cmd.Parameters.AddWithValue("email", email);
        cmd.Parameters.AddWithValue("status", (int)MemberStatus.Active);
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("舊版資料庫已有下列應用程式與 OAuth Client")]
    public async Task Given舊版應用程式(Table table)
    {
        var ownerId = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();

        foreach (var row in table.Rows)
        {
            var clientId = row["ClientId"];
            var status = (int)Enum.Parse<ApplicationStatus>(row["專案狀態"]);
            var consentType = row["ConsentType"];
            var rawScopes = row["Scopes"];
            var permissions = rawScopes == "__EMPTY__"
                ? string.Empty
                : JsonSerializer.Serialize(
                    new[] { "ept:authorization", "ept:token", "gt:authorization_code", "rst:code" }
                        .Concat(rawScopes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Select(s => $"scp:{s}")));

            var oauthAppId = Guid.NewGuid().ToString();
            this._oauthAppIds[clientId] = oauthAppId;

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

            if (row["寫入開發者專案"] == "是")
            {
                await using var devCmd = new NpgsqlCommand(
                    "insert into developer_applications (id, owner_member_id, client_id, name, description, contact_email, purpose, status, created_at, updated_at) "
                    + "values (@id, @ownerId, @clientId, @name, 'desc', 'dev@example.com', 'purpose', @status, now(), now())",
                    conn);
                devCmd.Parameters.AddWithValue("id", Guid.NewGuid());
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
            var authorizationId = Guid.NewGuid().ToString();
            this._authorizationIds[(email, clientId)] = authorizationId;
            var rawScopes = row["Scopes"];
            var scopes = rawScopes == "__WHITESPACE__"
                ? "   "
                : JsonSerializer.Serialize(rawScopes.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));

            await using var cmd = new NpgsqlCommand(
                "insert into openiddict_authorizations (id, application_id, creation_date, scopes, status, subject, type) "
                + "values (@id, @appId, now(), @scopes, @status, @subject, @type)",
                conn);
            cmd.Parameters.AddWithValue("id", authorizationId);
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

    [When("依 DeveloperApi、AdminApi、AuthServer、IdentityApi 順序升級套用欄位授權功能的資料庫 Migration")]
    public async Task When反向順序套用所有Migration()
    {
        await using var devDb = this.Developer();
        await devDb.Database.MigrateAsync();

        await using var adminDb = this.Admin();
        await adminDb.Database.MigrateAsync();

        await using var oauth = this.AuthServer();
        await oauth.Database.MigrateAsync();

        await using var identity = this.Identity();
        await identity.Database.MigrateAsync();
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

    [When("將 DeveloperApi 與 IdentityApi 回滾至欄位授權之前的 Migration 版本")]
    public async Task When回滾Migration()
    {
        await using var devDb = this.Developer();
        await devDb.GetService<IMigrator>().MigrateAsync("20261213120000_AddApplicationReviewFields");

        await using var identity = this.Identity();
        await identity.GetService<IMigrator>().MigrateAsync("20261226030522_AddOutboxFromName");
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
    [Then("資料表 {string} 應包含欄位 {string}")]
    public async Task Then資料表應包含欄位(string tableName, string columnsCsv)
    {
        await this.AssertTableExistsAsync(tableName);

        var actualColumns = await this.GetTableColumnsAsync(tableName);
        foreach (var expectedColumn in columnsCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            Assert.Contains(expectedColumn, actualColumns);
        }
    }

    [Then("資料表 {string} 不應包含欄位 {string}")]
    public async Task Then資料表不應包含欄位(string tableName, string columnName)
    {
        await this.AssertTableExistsAsync(tableName);
        var actualColumns = await this.GetTableColumnsAsync(tableName);
        Assert.DoesNotContain(columnName, actualColumns);
    }

    [Given("資料庫停在 {string} 版本且已有生效中欄位設定")]
    public async Task Given資料庫停在指定版本且已有欄位(string migrationId)
    {
        await this.Given空白資料庫();
        await using var devDb = this.Developer();
        await devDb.GetService<IMigrator>().MigrateAsync(migrationId);

        var appId = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await InsertDeveloperAppAsync(conn, appId, $"legacy-fc-{appId:N}");
        await InsertAppFieldConsentAsync(conn, appId, MemberConsentFields.StageApproved, MemberConsentFields.Nickname, "顯示暱稱");
    }

    [Then("所有 DbContext 中 DeveloperApi 應無待套用之 Migration")]
    public async Task ThenDeveloperApi無待套用Migration()
    {
        await using var devDb = this.Developer();
        Assert.Empty(await devDb.Database.GetPendingMigrationsAsync());
    }

    [Then("既有生效中欄位設定的 added_at 皆應為 null")]
    public async Task Then既有欄位AddedAt皆為Null()
    {
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("select count(*) from developer_application_field_consents where added_at is not null", conn);
        var nonNullCount = (long)(await cmd.ExecuteScalarAsync())!;
        Assert.Equal(0, nonNullCount);
    }

    [When("將 DeveloperApi 回滾至 {string} 版本")]
    public async Task WhenDeveloperApi回滾至(string migrationId)
    {
        await using var devDb = this.Developer();
        await devDb.GetService<IMigrator>().MigrateAsync(migrationId);
    }

    [Then("資料表 {string} 的欄位 {string} 型別應為 {string}")]
    public async Task Then欄位型別應為(string tableName, string columnName, string expectedType)
    {
        await this.AssertTableExistsAsync(tableName);

        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "select data_type from information_schema.columns where table_schema = 'public' and table_name = @table and column_name = @column",
            conn);
        cmd.Parameters.AddWithValue("table", tableName);
        cmd.Parameters.AddWithValue("column", columnName);
        var actualType = (string?)await cmd.ExecuteScalarAsync();
        Assert.Equal(expectedType, actualType);
    }

    [Then("資料表 {string} 與 {string} 應已移除")]
    public async Task Then資料表已移除(string table1, string table2)
    {
        Assert.False(await this.TableExistsAsync(table1), $"預期資料表 \"{table1}\" 於 Down() 後已移除。");
        Assert.False(await this.TableExistsAsync(table2), $"預期資料表 \"{table2}\" 於 Down() 後已移除。");
    }

    [Then("資料表 {string} 應允許同一欄位同時存在 {string} 與 {string}，但同 stage 重複寫入時應觸發唯一約束錯誤")]
    public async Task Then應用欄位唯一約束(string tableName, string stage1, string stage2)
    {
        await this.AssertTableExistsAsync(tableName);

        var appId = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await InsertDeveloperAppAsync(conn, appId, $"c-app-{appId:N}");

        await InsertAppFieldConsentAsync(conn, appId, stage1, MemberConsentFields.Nickname, "顯示暱稱");
        await InsertAppFieldConsentAsync(conn, appId, stage2, MemberConsentFields.Nickname, "顯示暱稱");

        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertAppFieldConsentAsync(conn, appId, stage1, MemberConsentFields.Nickname, "顯示暱稱"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
    }

    [Then("資料表 {string} 針對同一授權重複寫入相同欄位時應觸發唯一約束錯誤")]
    public async Task Then會員欄位唯一約束(string tableName)
    {
        await this.AssertTableExistsAsync(tableName);

        var memberId = Guid.NewGuid();
        var authId = Guid.NewGuid().ToString();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await InsertMemberAsync(conn, memberId, $"uniq_{memberId:N}@1111.com.tw");

        await InsertMemberFieldConsentAsync(conn, authId, memberId, "app-uniq", MemberConsentFields.Nickname, "顯示暱稱");
        var ex = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertMemberFieldConsentAsync(conn, authId, memberId, "app-uniq", MemberConsentFields.Nickname, "顯示暱稱"));
        Assert.Equal(PostgresErrorCodes.UniqueViolation, ex.SqlState);
    }

    [Then("資料表 {string} 與 {string} 應以 CHECK 約束拒絕非法 stage、非法 field 或空白 purpose")]
    public async Task ThenCheck約束(string appTable, string memberTable)
    {
        await this.AssertTableExistsAsync(appTable);
        await this.AssertTableExistsAsync(memberTable);

        var appId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await InsertDeveloperAppAsync(conn, appId, $"chk-app-{appId:N}");
        await InsertMemberAsync(conn, memberId, $"chk_{memberId:N}@1111.com.tw");

        var badStage = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertAppFieldConsentAsync(conn, appId, "Approved", MemberConsentFields.Nickname, "目的"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badStage.SqlState);

        var badAppField = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertAppFieldConsentAsync(conn, appId, MemberConsentFields.StageApproved, "status", "目的"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badAppField.SqlState);

        var badAppPurpose = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertAppFieldConsentAsync(conn, appId, MemberConsentFields.StageApproved, MemberConsentFields.Nickname, "   "));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badAppPurpose.SqlState);

        var badMemberField = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertMemberFieldConsentAsync(conn, Guid.NewGuid().ToString(), memberId, "chk-app", "auth_source", "目的"));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badMemberField.SqlState);

        var badMemberPurpose = await Assert.ThrowsAsync<PostgresException>(() =>
            InsertMemberFieldConsentAsync(conn, Guid.NewGuid().ToString(), memberId, "chk-app", MemberConsentFields.Email, " "));
        Assert.Equal(PostgresErrorCodes.CheckViolation, badMemberPurpose.SqlState);
    }

    [Then("應能透過 DeveloperApiDbContext、AdminApiDbContext 與 IdentityApiDbContext 正常讀寫欄位授權實體")]
    public async Task ThenEfCore讀寫驗證()
    {
        var appId = Guid.NewGuid();
        var memberId = Guid.NewGuid();
        var clientId = $"ef-app-{appId:N}";
        var authId = Guid.NewGuid().ToString();

        await using (var devDb = this.Developer())
        {
            devDb.Applications.Add(new DeveloperApplication
            {
                Id = appId,
                OwnerMemberId = Guid.NewGuid(),
                ClientId = clientId,
                Name = "EF Test App",
                Description = "desc",
                ContactEmail = "dev@example.com",
                Purpose = "purpose",
                Status = ApplicationStatus.Active,
                FieldChangeStatus = FieldChangeStatus.PendingReview,
                FieldChangeReviewComment = "待審中",
                CreatedAt = DateTimeOffset.UtcNow,
                UpdatedAt = DateTimeOffset.UtcNow,
            });
            devDb.ApplicationFieldConsents.Add(new DeveloperApplicationFieldConsent
            {
                Id = Guid.NewGuid(),
                ApplicationId = appId,
                Stage = MemberConsentFields.StagePending,
                Field = MemberConsentFields.PhoneNumber,
                Required = true,
                Purpose = "簡訊通知",
            });
            await devDb.SaveChangesAsync();
        }

        await using (var adminDb = this.Admin())
        {
            var managedApp = await adminDb.Applications.AsNoTracking().SingleAsync(a => a.Id == appId);
            Assert.Equal(FieldChangeStatus.PendingReview, managedApp.FieldChangeStatus);
            Assert.Equal("待審中", managedApp.FieldChangeReviewComment);

            var managedConsent = await adminDb.ApplicationFieldConsents.AsNoTracking().SingleAsync(c => c.ApplicationId == appId);
            Assert.Equal(MemberConsentFields.PhoneNumber, managedConsent.Field);
            Assert.True(managedConsent.Required);
        }

        await using (var identity = this.Identity())
        {
            identity.Members.Add(new Member
            {
                Id = memberId,
                SecurityStamp = "stamp",
                Email = $"ef_{memberId:N}@1111.com.tw",
                DisplayName = "EF 會員",
                CreatedAt = DateTimeOffset.UtcNow,
            });
            identity.MemberFieldConsents.Add(new MemberFieldConsent
            {
                Id = Guid.NewGuid(),
                AuthorizationId = authId,
                MemberId = memberId,
                ClientId = clientId,
                Field = MemberConsentFields.PhoneNumber,
                Required = true,
                Purpose = "簡訊通知",
                ConsentedAt = DateTimeOffset.UtcNow,
            });
            await identity.SaveChangesAsync();

            var saved = await identity.MemberFieldConsents.AsNoTracking().SingleAsync(c => c.AuthorizationId == authId);
            Assert.Equal(memberId, saved.MemberId);
            Assert.Null(saved.RevokedAt);
        }
    }

    [Then("應用程式 {string} 的生效中授權欄位應僅包含 {string}，皆為選填且具預設使用目的")]
    public async Task Then應用程式生效欄位應為(string clientId, string expectedCsv)
    {
        await this.AssertTableExistsAsync("developer_application_field_consents");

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
        await this.AssertTableExistsAsync("developer_application_field_consents");

        var rows = await this.GetApprovedAppFieldConsentsAsync(clientId);
        Assert.Empty(rows);
    }

    [Then("應用程式 {string} 的生效中授權欄位筆數仍應為 {int}")]
    public async Task Then應用程式生效欄位筆數(string clientId, int expectedCount)
    {
        await this.AssertTableExistsAsync("developer_application_field_consents");

        var rows = await this.GetApprovedAppFieldConsentsAsync(clientId);
        Assert.Equal(expectedCount, rows.Count);
    }

    [Then("上述所有應用程式皆不應具有 {string} 的授權欄位")]
    public async Task Then不應包含欄位(string forbiddenCsv)
    {
        await this.AssertTableExistsAsync("developer_application_field_consents");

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

    [Then("會員 {string} 對應用程式 {string} 應有生效中的同意欄位 {string}，且皆為選填、具預設使用目的並對應原授權編號")]
    public async Task Then會員生效同意欄位應為(string email, string clientId, string expectedCsv)
    {
        await this.AssertTableExistsAsync("member_field_consents");

        var memberId = this._memberIds[email];
        var expectedAuthId = this._authorizationIds[(email, clientId)];
        var expected = expectedCsv.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries).Order().ToList();
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);

        Assert.Equal(expected, rows.Select(r => r.Field).Order().ToList());
        foreach (var row in rows)
        {
            Assert.Equal(expectedAuthId, row.AuthorizationId);
            Assert.False(row.Required);
            Assert.False(string.IsNullOrWhiteSpace(row.Purpose));
            Assert.NotNull(row.ConsentedAt);
        }
    }

    [Then("會員 {string} 對應用程式 {string} 的生效中同意欄位應為空")]
    [Then("會員 {string} 對應用程式 {string} 的同意欄位應為空")]
    public async Task Then會員同意欄位為空(string email, string clientId)
    {
        await this.AssertTableExistsAsync("member_field_consents");

        var memberId = this._memberIds[email];
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);
        Assert.Empty(rows);
    }

    [Then("會員 {string} 對應用程式 {string} 的同意欄位筆數仍應為 {int}")]
    public async Task Then會員同意欄位筆數(string email, string clientId, int expectedCount)
    {
        await this.AssertTableExistsAsync("member_field_consents");

        var memberId = this._memberIds[email];
        var rows = await this.GetActiveMemberFieldConsentsAsync(memberId, clientId);
        Assert.Equal(expectedCount, rows.Count);
    }

    private static async Task InsertDeveloperAppAsync(NpgsqlConnection conn, Guid appId, string clientId)
    {
        await using var cmd = new NpgsqlCommand(
            "insert into developer_applications (id, owner_member_id, client_id, name, description, contact_email, purpose, status, created_at, updated_at) "
            + "values (@id, @ownerId, @clientId, 'test-app', 'desc', 'dev@example.com', 'purpose', 0, now(), now())",
            conn);
        cmd.Parameters.AddWithValue("id", appId);
        cmd.Parameters.AddWithValue("ownerId", Guid.NewGuid());
        cmd.Parameters.AddWithValue("clientId", clientId);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task InsertMemberAsync(NpgsqlConnection conn, Guid memberId, string email)
    {
        await using var cmd = new NpgsqlCommand(
            "insert into members (id, security_stamp, email, display_name, created_at, status, role) "
            + "values (@id, 'stamp', @email, '會員', now(), 0, 'member')",
            conn);
        cmd.Parameters.AddWithValue("id", memberId);
        cmd.Parameters.AddWithValue("email", email);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task InsertAppFieldConsentAsync(NpgsqlConnection conn, Guid appId, string stage, string field, string purpose)
    {
        await using var cmd = new NpgsqlCommand(
            "insert into developer_application_field_consents (id, application_id, stage, field, required, purpose) "
            + "values (@id, @appId, @stage, @field, false, @purpose)",
            conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("appId", appId);
        cmd.Parameters.AddWithValue("stage", stage);
        cmd.Parameters.AddWithValue("field", field);
        cmd.Parameters.AddWithValue("purpose", purpose);
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task InsertMemberFieldConsentAsync(NpgsqlConnection conn, string authId, Guid memberId, string clientId, string field, string purpose)
    {
        await using var cmd = new NpgsqlCommand(
            "insert into member_field_consents (id, authorization_id, member_id, client_id, field, required, purpose, consented_at) "
            + "values (@id, @authId, @memberId, @clientId, @field, false, @purpose, now())",
            conn);
        cmd.Parameters.AddWithValue("id", Guid.NewGuid());
        cmd.Parameters.AddWithValue("authId", authId);
        cmd.Parameters.AddWithValue("memberId", memberId);
        cmd.Parameters.AddWithValue("clientId", clientId);
        cmd.Parameters.AddWithValue("field", field);
        cmd.Parameters.AddWithValue("purpose", purpose);
        await cmd.ExecuteNonQueryAsync();
    }

    private async Task AssertTableExistsAsync(string tableName) =>
        Assert.True(await this.TableExistsAsync(tableName), $"預期資料表 \"{tableName}\" 應已由 Migration 建立，但資料庫中不存在。");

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

    private async Task<List<(string? AuthorizationId, string Field, bool Required, string Purpose, DateTimeOffset? ConsentedAt)>> GetActiveMemberFieldConsentsAsync(Guid memberId, string clientId)
    {
        var result = new List<(string?, string, bool, string, DateTimeOffset?)>();
        await using var conn = new NpgsqlConnection(this._connectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            """
            select authorization_id, field, required, purpose, consented_at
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
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.GetString(1),
                reader.GetBoolean(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetFieldValue<DateTimeOffset>(4)));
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
