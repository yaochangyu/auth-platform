using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthShared;
using AuthShared.ClientSecrets;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Npgsql;
using OpenIddict.Abstractions;
using Reqnroll;
using static OpenIddict.Abstractions.OpenIddictConstants;

namespace IdentityApi.Tests.Steps.OAuth;

[Binding]
public class FieldConsentSteps(AuthServerTestBase testBase, AuthorizeSteps authorize, TokenSteps token)
{
    private const string RedirectUri = "https://demo-backend.1111.com.tw/callback";

    private string _consentId = string.Empty;
    private string _pkceVerifier = string.Empty;
    private string _authCode = string.Empty;
    private string _clientSecret = string.Empty;
    private string _thirdPartyAccessToken = string.Empty;
    private string _thirdPartyIdToken = string.Empty;
    private string _thirdPartyRefreshToken = string.Empty;
    private readonly Dictionary<string, (Guid AppId, string Secret)> _apps = new();
    private Guid _developerAppId;
    private JsonElement _consentDetails;
    private JsonElement _dataResponse;
    private JsonElement _connectedAppsResponse;
    private Guid _connectedAppId;
    private JsonElement _problemResponse;

    [Given("該會員未填寫生日且手機號碼尚未驗證，但已填寫暱稱與學歷")]
    public async Task Given會員部分填寫資料()
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set birthday = null, phone_number = null, phone_verified_at = null, " +
            "display_name = '測試暱稱', education = '碩士' where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("該會員已填寫暱稱 {string}、學歷 {string}、通訊地址 {string} 與職稱 {string}")]
    public async Task Given會員填寫完整文字資料(string displayName, string education, string address, string jobTitle)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set display_name = @dn, education = @edu, address = @addr, job_title = @jt where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        cmd.Parameters.AddWithValue("dn", displayName);
        cmd.Parameters.AddWithValue("edu", education);
        cmd.Parameters.AddWithValue("addr", address);
        cmd.Parameters.AddWithValue("jt", jobTitle);
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("該會員未填寫生日且手機號碼 {string} 尚未驗證")]
    public async Task Given會員未驗證手機(string phone)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set birthday = null, phone_number = @phone, phone_verified_at = null where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        cmd.Parameters.AddWithValue("phone", phone);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("該會員完成手機號碼驗證")]
    public async Task When會員完成手機驗證()
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set phone_verified_at = now() where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        await cmd.ExecuteNonQueryAsync();
    }

    [Given("第三方應用 {string} 已核准下列欄位設定：")]
    public async Task Given第三方應用核准欄位(string clientId, Table table)
    {
        var (secretSet, plaintext, _) = ClientSecretSet.Empty.Issue(DateTimeOffset.UtcNow, TimeSpan.FromDays(7));
        this._clientSecret = plaintext;
        await TestClientSeeder.SaveConfidentialWithConsentTypeAsync(
            testBase.Factory.Services,
            clientId,
            secretSet,
            clientCredentials: false,
            suspended: false,
            consentType: ConsentTypes.Explicit,
            Scopes.OpenId, Scopes.Profile, Scopes.Email, Scopes.OfflineAccess);

        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();

        var ownerId = Guid.NewGuid();
        var appId = Guid.NewGuid();
        await using (var ensureApp = new NpgsqlCommand("""
            insert into developer_applications (id, owner_member_id, name, description, contact_email, purpose, status, client_id, created_at, updated_at, field_change_status)
            values (@id, @owner, @name, 'Field Consent 測試應用', 'dev@example.com', '測試用途', 0, @cid, now(), now(), 0)
            on conflict (client_id) do update set status = 0
            returning id
            """, conn))
        {
            ensureApp.Parameters.AddWithValue("id", appId);
            ensureApp.Parameters.AddWithValue("owner", ownerId);
            ensureApp.Parameters.AddWithValue("name", clientId);
            ensureApp.Parameters.AddWithValue("cid", clientId);
            this._developerAppId = (Guid)(await ensureApp.ExecuteScalarAsync())!;
            this._apps[clientId] = (this._developerAppId, plaintext);
        }

        await using (var clearCmd = new NpgsqlCommand(
            "delete from developer_application_field_consents where application_id = @appId and stage = 'approved'", conn))
        {
            clearCmd.Parameters.AddWithValue("appId", this._developerAppId);
            await clearCmd.ExecuteNonQueryAsync();
        }

        foreach (var row in table.Rows)
        {
            await using var insertField = new NpgsqlCommand("""
                insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
                values (gen_random_uuid(), @appId, 'approved', @field, @req, @purpose)
                """, conn);
            insertField.Parameters.AddWithValue("appId", this._developerAppId);
            insertField.Parameters.AddWithValue("field", row["field"]);
            insertField.Parameters.AddWithValue("req", bool.Parse(row["required"]));
            insertField.Parameters.AddWithValue("purpose", row["purpose"]);
            await insertField.ExecuteNonQueryAsync();
        }
    }

    [When("第三方應用 {string} 將欄位設定變更為 {string}")]
    public async Task When應用變更欄位設定(string clientId, string changeType)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();

        string sql = changeType switch
        {
            "新增選填欄位" => """
                insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
                values (gen_random_uuid(), @appId, 'approved', 'address', false, '寄送實體文件')
                """,
            "核准新增必要欄位" => """
                insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
                values (gen_random_uuid(), @appId, 'approved', 'job_title', true, '必要職稱資格')
                """,
            "選填改必要" => """
                update developer_application_field_consents
                set required = true
                where application_id = @appId and stage = 'approved' and field = 'education'
                """,
            "變更使用目的" => """
                update developer_application_field_consents
                set purpose = '用於行銷活動與帳單通知'
                where application_id = @appId and stage = 'approved' and field = 'email'
                """,
            _ => throw new ArgumentOutOfRangeException(nameof(changeType), changeType, null),
        };

        await using var cmd = new NpgsqlCommand(sql, conn);
        var appId = this._apps.TryGetValue(clientId, out var app) ? app.AppId : this._developerAppId;
        cmd.Parameters.AddWithValue("appId", appId);
        var affected = await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    [When("第三方應用 {string} 將欄位 {string} 改為選填")]
    public async Task When應用將欄位改為選填(string clientId, string field)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update developer_application_field_consents set required = false where application_id = @appId and stage = 'approved' and field = @field",
            conn);
        var appId = this._apps.TryGetValue(clientId, out var app) ? app.AppId : this._developerAppId;
        cmd.Parameters.AddWithValue("appId", appId);
        cmd.Parameters.AddWithValue("field", field);
        var affected = await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    [When("第三方應用 {string} 將欄位 {string} 改為必要")]
    public async Task When應用將欄位改為必要(string clientId, string field)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update developer_application_field_consents set required = true where application_id = @appId and stage = 'approved' and field = @field",
            conn);
        var appId = this._apps.TryGetValue(clientId, out var app) ? app.AppId : this._developerAppId;
        cmd.Parameters.AddWithValue("appId", appId);
        cmd.Parameters.AddWithValue("field", field);
        var affected = await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    [When("第三方應用 {string} 重新核准欄位 {string}，必要 {string}，目的 {string}")]
    public async Task When應用重新核准欄位(string clientId, string field, string required, string purpose)
    {
        testBase.Factory.TimeProvider.Advance(TimeSpan.FromSeconds(1));
        var now = testBase.Factory.TimeProvider.GetUtcNow();
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            insert into developer_application_field_consents (id, application_id, stage, field, required, purpose, added_at)
            values (gen_random_uuid(), @appId, 'approved', @field, @req, @purpose, @addedAt)
            """, conn);
        var appId = this._apps.TryGetValue(clientId, out var app) ? app.AppId : this._developerAppId;
        cmd.Parameters.AddWithValue("appId", appId);
        cmd.Parameters.AddWithValue("field", field);
        cmd.Parameters.AddWithValue("req", bool.Parse(required));
        cmd.Parameters.AddWithValue("purpose", purpose);
        cmd.Parameters.AddWithValue("addedAt", now);
        var affected = await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    [When("第三方應用 {string} 移除已核准欄位 {string}")]
    public async Task When應用移除欄位(string clientId, string field)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "delete from developer_application_field_consents where application_id = @appId and stage = 'approved' and field = @field",
            conn);
        var appId = this._apps.TryGetValue(clientId, out var app) ? app.AppId : this._developerAppId;
        cmd.Parameters.AddWithValue("appId", appId);
        cmd.Parameters.AddWithValue("field", field);
        var affected = await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, affected);
    }

    [Given("第三方應用 {string} 已核准 {int} 欄各自 {int} 字不重複目的的欄位設定")]
    public async Task Given核准7欄長目的設定(string clientId, int fieldCount, int purposeLength)
    {
        var fields = MemberConsentFields.All.Take(fieldCount).ToArray();
        var rng = new Random(202);
        var table = new Table("field", "required", "purpose");
        for (var i = 0; i < fields.Length; i++)
        {
            var sb = new StringBuilder(purposeLength);
            for (var j = 0; j < purposeLength; j++)
            {
                sb.Append((char)rng.Next(0x4E00, 0x9FA6));
            }

            table.AddRow(fields[i], (i % 2 == 0).ToString().ToLowerInvariant(), sb.ToString());
        }

        await this.Given第三方應用核准欄位(clientId, table);
    }

    [When("會員對第三方應用 {string} 發起授權並取得同意資訊")]
    public async Task When發起授權並取得同意資訊(string clientId)
    {
        var (verifier, challenge) = CreatePkce();
        this._pkceVerifier = verifier;
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email",
            ["state"] = "state-fc",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);

        this._consentId = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["consent_id"].ToString();
        Assert.False(string.IsNullOrEmpty(this._consentId));

        await this.GetConsentDetailsAsync(this._consentId);
    }

    [When("會員以同一個 consent_id 再次取得同意資訊")]
    [When("會員以新的 consent_id 取得同意資訊")]
    public Task When以ConsentId取得同意資訊() => this.GetConsentDetailsAsync(this._consentId);

    private async Task GetConsentDetailsAsync(string consentId)
    {
        using var detailsReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/oauth/consent/{consentId}");
        detailsReq.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(detailsReq);
        if (testBase.LastResponse.IsSuccessStatusCode)
        {
            this._consentDetails = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [Then("取得的 consent_id 長度應小於 {int}")]
    public void ThenConsentId長度應小於(int maxLength) =>
        Assert.True(this._consentId.Length < maxLength, $"consent_id 長度為 {this._consentId.Length}，應小於 {maxLength}");

    [When("會員對第三方應用 {string} 發起授權並僅勾選欄位 {string} 同意")]
    [When("會員對第三方應用 {string} 發起授權並勾選欄位 {string} 同意")]
    [When("會員對第三方應用 {string} 發起授權並嘗試只勾選欄位 {string} 提交同意")]
    [When("會員對第三方應用 {string} 再次發起授權並勾選 {string} 完成重新同意")]
    public async Task When發起授權並同意欄位(string clientId, string fields)
    {
        var (verifier, challenge) = CreatePkce();
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email",
            ["state"] = "state-fc",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);

        this._consentId = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["consent_id"].ToString();
        Assert.False(string.IsNullOrEmpty(this._consentId));

        var formPairs = new List<KeyValuePair<string, string>>
        {
            new("decision", "approve"),
            new("scope", "openid"),
            new("scope", "profile"),
            new("scope", "email"),
        };
        foreach (var field in fields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            formPairs.Add(new("field", field));
        }

        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{this._consentId}")
        {
            Content = new FormUrlEncodedContent(formPairs),
        };
        postReq.Headers.Add("Cookie", authorize.Cookie);
        var postRes = await testBase.Client.SendAsync(postReq);
        Assert.Equal(302, (int)postRes.StatusCode);

        using var followReq = new HttpRequestMessage(HttpMethod.Get, postRes.Headers.Location!.ToString());
        followReq.Headers.Add("Cookie", authorize.Cookie);
        var followRes = await testBase.Client.SendAsync(followReq);
        Assert.Equal(302, (int)followRes.StatusCode);

        var code = QueryHelpers.ParseQuery(followRes.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code));

        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = clientId,
                ["client_secret"] = this._clientSecret,
                ["code_verifier"] = verifier,
            }),
        };
        var tokenRes = await testBase.Client.SendAsync(tokenReq);
        Assert.Equal(200, (int)tokenRes.StatusCode);
        var tokenJson = await tokenRes.Content.ReadFromJsonAsync<JsonElement>();
        this._thirdPartyAccessToken = tokenJson.GetProperty("access_token").GetString()!;
    }

    [When("會員對第三方應用 {string} 發起含 offline_access 的授權並勾選欄位 {string} 同意且換票")]
    public async Task When發起含OfflineAccess授權並同意且換票(string clientId, string fields)
    {
        var (verifier, challenge) = CreatePkce();
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email offline_access",
            ["state"] = "state-fc",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);

        this._consentId = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["consent_id"].ToString();
        Assert.False(string.IsNullOrEmpty(this._consentId));

        var formPairs = new List<KeyValuePair<string, string>>
        {
            new("decision", "approve"),
            new("scope", "openid"),
            new("scope", "profile"),
            new("scope", "email"),
            new("scope", "offline_access"),
        };
        foreach (var field in fields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            formPairs.Add(new("field", field));
        }

        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{this._consentId}")
        {
            Content = new FormUrlEncodedContent(formPairs),
        };
        postReq.Headers.Add("Cookie", authorize.Cookie);
        var postRes = await testBase.Client.SendAsync(postReq);
        Assert.Equal(302, (int)postRes.StatusCode);

        using var followReq = new HttpRequestMessage(HttpMethod.Get, postRes.Headers.Location!.ToString());
        followReq.Headers.Add("Cookie", authorize.Cookie);
        var followRes = await testBase.Client.SendAsync(followReq);
        Assert.Equal(302, (int)followRes.StatusCode);

        var code = QueryHelpers.ParseQuery(followRes.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code));

        await this.ExchangeThirdPartyCodeAsync(clientId, code, verifier);
    }

    [When("會員對第三方應用 {string} 重新發起含 offline_access 的授權並直接換票")]
    public async Task When重新發起含OfflineAccess授權並直接換票(string clientId)
    {
        var (verifier, challenge) = CreatePkce();
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email offline_access",
            ["state"] = "state-fc",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);

        var code = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code));

        await this.ExchangeThirdPartyCodeAsync(clientId, code, verifier);
    }

    [When("以第三方 Refresh Token 對應用 {string} 續約")]
    public async Task When以第三方RefreshToken續約(string clientId)
    {
        var secret = this._apps.TryGetValue(clientId, out var app) ? app.Secret : this._clientSecret;
        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "refresh_token",
                ["refresh_token"] = this._thirdPartyRefreshToken,
                ["client_id"] = clientId,
                ["client_secret"] = secret,
            }),
        };
        var tokenRes = await testBase.Client.SendAsync(tokenReq);
        Assert.Equal(200, (int)tokenRes.StatusCode);
        var tokenJson = await tokenRes.Content.ReadFromJsonAsync<JsonElement>();
        this._thirdPartyAccessToken = tokenJson.GetProperty("access_token").GetString()!;
        this._thirdPartyIdToken = tokenJson.GetProperty("id_token").GetString()!;
        this._thirdPartyRefreshToken = tokenJson.GetProperty("refresh_token").GetString()!;
    }

    [When("會員送出已取得的同意表單並勾選欄位 {string}")]
    public async Task When送出已取得同意表單(string fields)
    {
        var formPairs = new List<KeyValuePair<string, string>>
        {
            new("decision", "approve"),
            new("scope", "openid"),
            new("scope", "profile"),
            new("scope", "email"),
        };
        foreach (var field in fields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            formPairs.Add(new("field", field));
        }

        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{this._consentId}")
        {
            Content = new FormUrlEncodedContent(formPairs),
        };
        postReq.Headers.Add("Cookie", authorize.Cookie);
        var postRes = await testBase.Client.SendAsync(postReq);
        Assert.Equal(302, (int)postRes.StatusCode);

        using var followReq = new HttpRequestMessage(HttpMethod.Get, postRes.Headers.Location!.ToString());
        followReq.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(followReq);
    }

    [Then("授權端點應再次要求同意而非直接核發授權碼")]
    public void Then授權端點應再次要求同意()
    {
        Assert.Equal(302, (int)testBase.LastResponse!.StatusCode);
        var location = testBase.LastResponse.Headers.Location!;
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.False(query.ContainsKey("code"), $"不應直接核發授權碼，實際導向：{location}");
        Assert.True(query.ContainsKey("consent_id"), $"應再次要求同意並附帶 consent_id，實際導向：{location}");
        this._consentId = query["consent_id"].ToString();
    }

    [Then("授權端點應直接核發授權碼")]
    public void Then授權端點應直接核發授權碼()
    {
        Assert.Equal(302, (int)testBase.LastResponse!.StatusCode);
        var location = testBase.LastResponse.Headers.Location!;
        var query = QueryHelpers.ParseQuery(location.Query);
        this._authCode = query["code"].ToString();
        Assert.False(string.IsNullOrEmpty(this._authCode), $"應直接核發授權碼，實際導向：{location}");
    }

    [When("以取得的授權碼對應用 {string} 換票")]
    public Task When以取得的授權碼換票(string clientId) =>
        this.ExchangeThirdPartyCodeAsync(clientId, this._authCode, this._pkceVerifier);

    [Then("同意資訊應包含變更類型 {string} 的新設定")]
    public void Then同意資訊應包含變更類型新設定(string changeType)
    {
        var table = new Table("field", "label", "required", "purpose", "isFilled");
        table.AddRow("nickname", "暱稱", "true", "顯示名稱", "true");
        table.AddRow("email", "Email", "false", changeType == "變更使用目的" ? "用於行銷活動與帳單通知" : "寄送通知", "true");
        table.AddRow("education", "學歷", changeType == "選填改必要" ? "true" : "false", "學歷媒合", "false");
        if (changeType == "核准新增必要欄位")
        {
            table.AddRow("job_title", "職稱", "true", "必要職稱資格", "false");
        }
        else if (changeType == "新增選填欄位")
        {
            table.AddRow("address", "通訊地址", "false", "寄送實體文件", "false");
        }

        this.Then同意資訊欄位清單應符合(table);
    }

    [Then("已連結應用 {string} 應列出變更類型 {string} 的授權欄位")]
    public void Then已連結應用應列出變更類型授權欄位(string clientId, string changeType)
    {
        var table = new Table("field", "label", "required", "purpose");
        table.AddRow("nickname", "暱稱", "true", "顯示名稱");
        table.AddRow("email", "Email", "false", changeType == "變更使用目的" ? "用於行銷活動與帳單通知" : "寄送通知");
        table.AddRow("education", "學歷", changeType == "選填改必要" ? "true" : "false", "學歷媒合");
        if (changeType == "核准新增必要欄位")
        {
            table.AddRow("job_title", "職稱", "true", "必要職稱資格");
        }
        else if (changeType == "新增選填欄位")
        {
            table.AddRow("address", "通訊地址", "false", "寄送實體文件");
        }

        this.Then已連結應用應列出欄位(clientId, table);
    }

    [Given("持有以舊格式簽發的 consent_id")]
    public void Given持有舊格式ConsentId()
    {
        var dp = testBase.Factory.Services.GetRequiredService<IDataProtectionProvider>();
        var protector = dp.CreateProtector("AuthServer.ConsentTicket");
        var legacyPayload = new
        {
            Id = Guid.NewGuid(),
            MemberId = authorize.MemberId,
            ClientId = "field-consent-app",
            RedirectUri,
            State = "state-legacy",
            Scopes = new[] { "openid", "profile", "email" },
            AuthorizeQuery = "?client_id=field-consent-app",
            ExpiresAt = testBase.Factory.TimeProvider.GetUtcNow().AddMinutes(5),
        };
        this._consentId = protector.Protect(JsonSerializer.Serialize(legacyPayload));
    }

    [Given("持有 {string} 的 consent_id")]
    public void Given持有異常V2ConsentId(string kind)
    {
        var dp = testBase.Factory.Services.GetRequiredService<IDataProtectionProvider>();
        var protector = dp.CreateProtector("AuthServer.ConsentTicket.v2");

        byte[] rawPayload;
        if (kind == "v2 金鑰加密但非 Brotli 資料")
        {
            rawPayload = "not-brotli-data"u8.ToArray();
        }
        else if (kind == "v2 金鑰加密但缺少 ApprovedFields")
        {
            var jsonBytes = JsonSerializer.SerializeToUtf8Bytes(new
            {
                Id = Guid.NewGuid(),
                MemberId = authorize.MemberId,
                ClientId = "field-consent-app",
                RedirectUri,
                State = "state-no-fields",
                Scopes = new[] { "openid", "profile" },
                AuthorizeQuery = "?client_id=field-consent-app",
                ExpiresAt = testBase.Factory.TimeProvider.GetUtcNow().AddMinutes(5),
            });
            using var output = new MemoryStream();
            using (var brotli = new System.IO.Compression.BrotliStream(output, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
            {
                brotli.Write(jsonBytes);
            }

            rawPayload = output.ToArray();
        }
        else
        {
            throw new ArgumentOutOfRangeException(nameof(kind), kind, null);
        }

        this._consentId = WebEncoders.Base64UrlEncode(protector.Protect(rawPayload));
    }

    [When("以該 consent_id 呼叫 GET 同意資訊")]
    public Task When以該ConsentId呼叫Get() => this.GetConsentDetailsAsync(this._consentId);

    [When("以該 consent_id 送出同意決定 {string}")]
    public async Task When以該ConsentId送出決定(string decision)
    {
        using var postReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{this._consentId}")
        {
            Content = new FormUrlEncodedContent([
                new KeyValuePair<string, string>("decision", decision),
                new KeyValuePair<string, string>("scope", "openid"),
            ]),
        };
        postReq.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(postReq);
    }

    [Then("已連結應用程式清單應不包含 {string}")]
    public void Then已連結應用程式清單應不包含(string clientId)
    {
        var app = this._connectedAppsResponse.GetProperty("items").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("appIdentifier").GetString() == clientId);
        Assert.Equal(JsonValueKind.Undefined, app.ValueKind);
    }

    [Then("第三方 ID Token 應包含欄位 {string}")]
    public void Then第三方IdToken應包含(string claims)
        => AssertJwtContainsClaims(this._thirdPartyIdToken, claims);

    [Then("第三方 ID Token 應包含欄位 {string} 且不包含 {string}")]
    public void Then第三方IdToken應包含且不包含(string expectedClaims, string forbiddenClaims)
    {
        AssertJwtContainsClaims(this._thirdPartyIdToken, expectedClaims);
        AssertJwtExcludesClaims(this._thirdPartyIdToken, forbiddenClaims);
    }

    [Then("第三方 ID Token 的 email_verified 應為 true")]
    public void Then第三方IdTokenEmailVerified應為True()
    {
        var jwt = new JsonWebToken(this._thirdPartyIdToken);
        Assert.True(jwt.TryGetPayloadValue<bool>("email_verified", out var verified) && verified);
    }

    [Then("第三方 ID Token 的 email_verified 應為 false")]
    public void Then第三方IdTokenEmailVerified應為False()
    {
        var jwt = new JsonWebToken(this._thirdPartyIdToken);
        Assert.True(jwt.TryGetPayloadValue<bool>("email_verified", out var verified) && !verified);
    }

    [Then("第一方 ID Token 應包含欄位 {string}")]
    public void Then第一方IdToken應包含(string claims)
        => AssertJwtContainsClaims(token.IdToken, claims);

    private async Task ExchangeThirdPartyCodeAsync(string clientId, string code, string verifier)
    {
        var secret = this._apps.TryGetValue(clientId, out var app) ? app.Secret : this._clientSecret;
        using var tokenReq = new HttpRequestMessage(HttpMethod.Post, "/connect/token")
        {
            Content = new FormUrlEncodedContent(new Dictionary<string, string>
            {
                ["grant_type"] = "authorization_code",
                ["code"] = code,
                ["redirect_uri"] = RedirectUri,
                ["client_id"] = clientId,
                ["client_secret"] = secret,
                ["code_verifier"] = verifier,
            }),
        };
        var tokenRes = await testBase.Client.SendAsync(tokenReq);
        Assert.Equal(200, (int)tokenRes.StatusCode);
        var tokenJson = await tokenRes.Content.ReadFromJsonAsync<JsonElement>();
        this._thirdPartyAccessToken = tokenJson.GetProperty("access_token").GetString()!;
        this._thirdPartyIdToken = tokenJson.GetProperty("id_token").GetString()!;
        if (tokenJson.TryGetProperty("refresh_token", out var refresh))
        {
            this._thirdPartyRefreshToken = refresh.GetString()!;
        }
    }

    private static void AssertJwtContainsClaims(string rawJwt, string claims)
    {
        var jwt = new JsonWebToken(rawJwt);
        foreach (var claim in claims.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(jwt.TryGetPayloadValue<object>(claim, out _), $"ID Token 應包含 claim {claim}，實際 payload：{jwt.EncodedPayload}");
        }
    }

    private static void AssertJwtExcludesClaims(string rawJwt, string claims)
    {
        var jwt = new JsonWebToken(rawJwt);
        foreach (var claim in claims.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.False(jwt.TryGetPayloadValue<object>(claim, out _), $"ID Token 不應包含 claim {claim}");
        }
    }

    [Then("以第三方應用 {string} 帶 prompt=none 發起授權應回傳 consent_required")]
    public async Task ThenPromptNone回傳ConsentRequired(string clientId)
    {
        var authRes = await this.SendPromptNoneAuthorizeAsync(clientId);
        Assert.Equal(302, (int)authRes.StatusCode);
        Assert.Equal("consent_required", QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["error"].ToString());
    }

    [Then("以第三方應用 {string} 帶 prompt=none 發起授權應直接核發授權碼")]
    public async Task ThenPromptNone直接核發授權碼(string clientId)
    {
        var authRes = await this.SendPromptNoneAuthorizeAsync(clientId);
        Assert.Equal(302, (int)authRes.StatusCode);
        var location = authRes.Headers.Location!;
        Assert.Equal(RedirectUri, location.GetLeftPart(UriPartial.Path));
        var query = QueryHelpers.ParseQuery(location.Query);
        Assert.False(string.IsNullOrEmpty(query["code"].ToString()));
        Assert.False(query.ContainsKey("error"));
    }

    private async Task<HttpResponseMessage> SendPromptNoneAuthorizeAsync(string clientId)
    {
        var (_, challenge) = CreatePkce();
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email",
            ["state"] = "state-fc",
            ["prompt"] = "none",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        return await testBase.Client.SendAsync(authReq);
    }

    [When("會員對第三方應用 {string} 再次發起授權並按下拒絕")]
    public async Task When再次發起授權並拒絕(string clientId)
    {
        var (_, challenge) = CreatePkce();
        var authUrl = QueryHelpers.AddQueryString("/connect/authorize", new Dictionary<string, string?>
        {
            ["client_id"] = clientId,
            ["response_type"] = "code",
            ["redirect_uri"] = RedirectUri,
            ["scope"] = "openid profile email",
            ["state"] = "state-fc",
            ["code_challenge"] = challenge,
            ["code_challenge_method"] = "S256",
        });

        using var authReq = new HttpRequestMessage(HttpMethod.Get, authUrl);
        authReq.Headers.Add("Cookie", authorize.Cookie);
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);
        var location = authRes.Headers.Location!;
        var consentId = QueryHelpers.ParseQuery(location.Query)["consent_id"].ToString();
        Assert.False(string.IsNullOrEmpty(consentId));

        using var denyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{consentId}")
        {
            Content = new FormUrlEncodedContent([new KeyValuePair<string, string>("decision", "deny")]),
        };
        denyReq.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(denyReq);
    }

    [Then("應導回第三方 redirect_uri 且 error 為 {string}")]
    public void Then導回Error(string expectedError)
    {
        Assert.Equal(302, (int)testBase.LastResponse!.StatusCode);
        var location = testBase.LastResponse.Headers.Location!;
        Assert.Equal(RedirectUri, location.GetLeftPart(UriPartial.Path));
        Assert.Equal(expectedError, QueryHelpers.ParseQuery(location.Query)["error"].ToString());
    }

    [When("以取得的第三方 Access Token 呼叫 GET \\/connect\\/userinfo")]
    [When("以原本取得的第三方 Access Token 呼叫 GET \\/connect\\/userinfo")]
    public Task When呼叫UserInfo() => this.CallDataEndpointAsync("/connect/userinfo", this._thirdPartyAccessToken);

    [When("以取得的第三方 Access Token 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When呼叫第三方Profile() => this.CallDataEndpointAsync("/api/v1/member/profile", this._thirdPartyAccessToken);

    [When("以第一方 Access Token 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When呼叫第一方Profile() => this.CallDataEndpointAsync("/api/v1/member/profile", token.AccessToken);

    [When("以第一方 Session Cookie 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public async Task When以Cookie呼叫第一方Profile()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        req.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
        if (testBase.LastResponse.IsSuccessStatusCode)
        {
            this._dataResponse = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [Then("同意資訊的欄位清單應符合：")]
    public void Then同意資訊欄位清單應符合(Table table)
    {
        Assert.True(this._consentDetails.TryGetProperty("fields", out var fieldsProp), "ConsentDetails 應包含 fields 屬性");
        var actual = fieldsProp.EnumerateArray().ToDictionary(x => x.GetProperty("field").GetString()!);
        Assert.Equal(table.RowCount, actual.Count);

        foreach (var row in table.Rows)
        {
            var code = row["field"];
            Assert.True(actual.TryGetValue(code, out var item), $"缺少欄位 {code}");
            Assert.Equal(row["label"], item.GetProperty("label").GetString());
            Assert.Equal(bool.Parse(row["required"]), item.GetProperty("required").GetBoolean());
            Assert.Equal(row["purpose"], item.GetProperty("purpose").GetString());
            Assert.Equal(bool.Parse(row["isFilled"]), item.GetProperty("isFilled").GetBoolean());
        }
    }

    [Then("資料回應應包含欄位 {string}")]
    public void Then資料應包含欄位(string fields)
    {
        foreach (var f in fields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(this._dataResponse.TryGetProperty(f, out _), $"回應應包含欄位 {f}，實際回應：{this._dataResponse}");
        }
    }

    [Then("資料回應應包含欄位 {string} 且不包含 {string}")]
    public void Then資料應包含且不包含(string expectedFields, string forbiddenFields)
    {
        this.Then資料應包含欄位(expectedFields);
        foreach (var f in forbiddenFields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.False(this._dataResponse.TryGetProperty(f, out _), $"回應不應包含欄位 {f}，實際回應：{this._dataResponse}");
        }
    }

    [Then("資料回應的欄位 {string} 應為 null")]
    public void Then欄位應為Null(string field)
    {
        Assert.True(this._dataResponse.TryGetProperty(field, out var prop), $"回應應包含欄位 {field}");
        Assert.Equal(JsonValueKind.Null, prop.ValueKind);
    }

    [Then("資料回應的欄位 {string} 應為 {string}")]
    public void Then欄位應為字串(string field, string expected)
    {
        Assert.True(this._dataResponse.TryGetProperty(field, out var prop), $"回應應包含欄位 {field}");
        Assert.Equal(expected, prop.GetString());
    }

    [When("會員查詢已連結應用程式清單")]
    public async Task When查詢已連結應用程式清單()
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/connected-apps");
        req.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
        if (testBase.LastResponse.IsSuccessStatusCode)
        {
            this._connectedAppsResponse = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [Then("已連結應用 {string} 應列出授權欄位：")]
    public void Then已連結應用應列出欄位(string clientId, Table table)
    {
        var app = this._connectedAppsResponse.GetProperty("items").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("appIdentifier").GetString() == clientId);
        Assert.NotEqual(JsonValueKind.Undefined, app.ValueKind);
        this._connectedAppId = app.GetProperty("appId").GetGuid();

        Assert.True(app.TryGetProperty("consentedFields", out var fieldsProp), "ConnectedAppDto 應包含 consentedFields");
        var actual = fieldsProp.EnumerateArray().ToDictionary(x => x.GetProperty("field").GetString()!);
        Assert.Equal(table.RowCount, actual.Count);

        foreach (var row in table.Rows)
        {
            var code = row["field"];
            Assert.True(actual.TryGetValue(code, out var item), $"缺少已授權欄位 {code}");
            Assert.Equal(row["label"], item.GetProperty("label").GetString());
            Assert.Equal(bool.Parse(row["required"]), item.GetProperty("required").GetBoolean());
            Assert.Equal(row["purpose"], item.GetProperty("purpose").GetString());
        }
    }

    [When("會員持第三方 Access Token 嘗試收回應用 {string} 的欄位 {string}")]
    public async Task When持Bearer收回欄位(string appName, string field)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/connected-apps/{this._connectedAppId}/fields/{field}");
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", this._thirdPartyAccessToken);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
    }

    [Given("第三方應用 {string} 未核准任何欄位設定")]
    public Task Given第三方應用未核准任何欄位(string clientId) =>
        this.Given第三方應用核准欄位(clientId, new Table("field", "required", "purpose"));

    [Given("該會員的暱稱與 Email 皆為空白字串")]
    public async Task Given會員暱稱與Email為空白()
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set display_name = '   ', email = '' where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        await cmd.ExecuteNonQueryAsync();
    }

    [Then("資料回應的欄位 {string} 應為 false")]
    public void Then欄位應為False(string field)
    {
        Assert.True(this._dataResponse.TryGetProperty(field, out var prop), $"回應應包含欄位 {field}");
        Assert.Equal(JsonValueKind.False, prop.ValueKind);
    }

    [When("會員以 Session Cookie 收回應用 {string} 的選填欄位 {string}")]
    [When("會員以 Session Cookie 嘗試收回應用 {string} 的選填欄位 {string}")]
    [When("會員以 Session Cookie 嘗試收回應用 {string} 的必要欄位 {string}")]
    [When("會員以 Session Cookie 嘗試收回應用 {string} 的非法欄位 {string}")]
    public async Task When以Cookie收回欄位(string appName, string field)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/connected-apps/{this._connectedAppId}/fields/{field}");
        req.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
        if (!testBase.LastResponse.IsSuccessStatusCode && testBase.LastResponse.Content.Headers.ContentLength > 0)
        {
            this._problemResponse = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [When("會員以 Session Cookie 嘗試收回不存在的應用授權欄位 {string}")]
    public async Task When收回不存在應用欄位(string field)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/connected-apps/{Guid.NewGuid()}/fields/{field}");
        req.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
    }

    [Then("回應 ProblemDetails type 應為 {string}")]
    public void ThenProblemType應為(string expectedType)
    {
        Assert.True(this._problemResponse.TryGetProperty("type", out var typeProp), "回應應包含 ProblemDetails type");
        Assert.Equal(expectedType, typeProp.GetString());
    }

    private async Task CallDataEndpointAsync(string path, string accessToken)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, path);
        req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
        if (testBase.LastResponse.IsSuccessStatusCode)
        {
            this._dataResponse = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    private static (string Verifier, string Challenge) CreatePkce()
    {
        var verifier = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var challenge = WebEncoders.Base64UrlEncode(SHA256.HashData(Encoding.ASCII.GetBytes(verifier)));
        return (verifier, challenge);
    }
}
