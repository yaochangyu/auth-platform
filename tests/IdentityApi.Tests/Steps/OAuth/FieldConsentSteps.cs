using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AuthShared.ClientSecrets;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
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
    private string _clientSecret = string.Empty;
    private string _thirdPartyAccessToken = string.Empty;
    private Guid _developerAppId;
    private string? _clientId;
    private JsonElement _consentDetails;
    private JsonElement _dataResponse;
    private JsonElement _connectedAppsResponse;
    private Guid _connectedAppId;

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

    [Given("該會員已填寫暱稱 {string}、學歷 {string} 與職稱 {string}")]
    public async Task Given會員填寫暱稱學歷職稱(string displayName, string education, string jobTitle)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "update members set display_name = @dn, education = @edu, job_title = @jt where id = @id",
            conn);
        cmd.Parameters.AddWithValue("id", authorize.MemberId);
        cmd.Parameters.AddWithValue("dn", displayName);
        cmd.Parameters.AddWithValue("edu", education);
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
        this._clientId = clientId;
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

    [When("第三方應用 {string} 的核准欄位新增 {string} 設為必要且目的為 {string}")]
    public async Task When應用新增必要欄位(string clientId, string field, string purpose)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand("""
            insert into developer_application_field_consents (id, application_id, stage, field, required, purpose)
            values (gen_random_uuid(), @appId, 'approved', @field, true, @purpose)
            """, conn);
        cmd.Parameters.AddWithValue("appId", this._developerAppId);
        cmd.Parameters.AddWithValue("field", field);
        cmd.Parameters.AddWithValue("purpose", purpose);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("第三方應用 {string} 移除已核准欄位 {string}")]
    public async Task When應用移除欄位(string clientId, string field)
    {
        await using var conn = new NpgsqlConnection(TestRunHooks.ConnectionString);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(
            "delete from developer_application_field_consents where application_id = @appId and stage = 'approved' and field = @field",
            conn);
        cmd.Parameters.AddWithValue("appId", this._developerAppId);
        cmd.Parameters.AddWithValue("field", field);
        await cmd.ExecuteNonQueryAsync();
    }

    [When("會員對第三方應用 {string} 發起授權並取得同意資訊")]
    public async Task When發起授權並取得同意資訊(string clientId)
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

        this._consentId = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["consent_id"]!;
        Assert.False(string.IsNullOrEmpty(this._consentId));

        using var detailsReq = new HttpRequestMessage(HttpMethod.Get, $"/api/v1/oauth/consent/{this._consentId}");
        detailsReq.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(detailsReq);
        if (testBase.LastResponse.IsSuccessStatusCode)
        {
            this._consentDetails = await testBase.LastResponse.Content.ReadFromJsonAsync<JsonElement>();
        }
    }

    [When("會員對第三方應用 {string} 發起授權並僅勾選欄位 {string} 同意")]
    [When("會員對第三方應用 {string} 發起授權並勾選欄位 {string} 同意")]
    [When("會員對第三方應用 {string} 發起授權並嘗試只勾選欄位 {string} 提交同意")]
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

        this._consentId = QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["consent_id"]!;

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

        var code = QueryHelpers.ParseQuery(followRes.Headers.Location!.Query)["code"]!;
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

    [Then("以第三方應用 {string} 帶 prompt=none 發起授權應回傳 consent_required")]
    public async Task ThenPromptNone回傳ConsentRequired(string clientId)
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
        var authRes = await testBase.Client.SendAsync(authReq);
        Assert.Equal(302, (int)authRes.StatusCode);
        Assert.Equal("consent_required", QueryHelpers.ParseQuery(authRes.Headers.Location!.Query)["error"]);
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
        Assert.Equal(expectedError, QueryHelpers.ParseQuery(location.Query)["error"]);
    }

    [When("以取得的第三方 Access Token 呼叫 GET \\/connect\\/userinfo")]
    [When("以原本取得的第三方 Access Token 呼叫 GET \\/connect\\/userinfo")]
    public Task When呼叫UserInfo() => this.CallDataEndpointAsync("/connect/userinfo", this._thirdPartyAccessToken);

    [When("以取得的第三方 Access Token 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When呼叫第三方Profile() => this.CallDataEndpointAsync("/api/v1/member/profile", this._thirdPartyAccessToken);

    [When("以第一方 Access Token 呼叫 GET \\/api\\/v1\\/member\\/profile")]
    public Task When呼叫第一方Profile() => this.CallDataEndpointAsync("/api/v1/member/profile", token.AccessToken);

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

    [Then("第三方資料回應應包含欄位 {string}")]
    public void Then資料應包含欄位(string fields)
    {
        foreach (var f in fields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.True(this._dataResponse.TryGetProperty(f, out _), $"回應應包含欄位 {f}，實際回應：{this._dataResponse}");
        }
    }

    [Then("第三方資料回應應包含欄位 {string} 且不包含 {string}")]
    public void Then資料應包含且不包含(string expectedFields, string forbiddenFields)
    {
        this.Then資料應包含欄位(expectedFields);
        foreach (var f in forbiddenFields.Split('、', StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.False(this._dataResponse.TryGetProperty(f, out _), $"回應不應包含欄位 {f}，實際回應：{this._dataResponse}");
        }
    }

    [Then("第三方資料回應的欄位 {string} 應為 null")]
    public void Then欄位應為Null(string field)
    {
        Assert.True(this._dataResponse.TryGetProperty(field, out var prop), $"回應應包含欄位 {field}");
        Assert.Equal(JsonValueKind.Null, prop.ValueKind);
    }

    [Then("第三方資料回應的欄位 {string} 應為 {string}")]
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
    public void Then已連結應用應列出欄位(string appName, Table table)
    {
        var app = this._connectedAppsResponse.GetProperty("items").EnumerateArray()
            .FirstOrDefault(x => x.GetProperty("appName").GetString() == appName);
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

    [When("會員以 Session Cookie 收回應用 {string} 的選填欄位 {string}")]
    [When("會員以 Session Cookie 嘗試收回應用 {string} 的必要欄位 {string}")]
    public async Task When以Cookie收回欄位(string appName, string field)
    {
        using var req = new HttpRequestMessage(HttpMethod.Delete, $"/api/v1/member/connected-apps/{this._connectedAppId}/fields/{field}");
        req.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(req);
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
