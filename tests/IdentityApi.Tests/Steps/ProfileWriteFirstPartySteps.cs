using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using IdentityApi.Tests.Steps.OAuth;
using IdentityApi.Tests.Support;
using Microsoft.AspNetCore.WebUtilities;
using Reqnroll;

namespace IdentityApi.Tests.Steps;

[Binding]
public class ProfileWriteFirstPartySteps(
    AuthServerTestBase testBase,
    AuthorizeSteps authorize,
    TokenSteps token)
{
    [Given("會員已完成第三方 Client \"([^\"]*)\" 授權並取得含範疇 \"([^\"]*)\" 的 Access Token")]
    public async Task Given第三方取得Token(string clientId, string scopes)
    {
        var scopeList = scopes.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        await authorize.AuthorizeAsync(
            clientId,
            AuthorizeSteps.Challenge(),
            "S256",
            AuthorizeSteps.RedirectUriOf(clientId),
            scope: scopes);

        var consentId = QueryHelpers.ParseQuery(authorize.Location!.Query)["consent_id"].ToString();
        Assert.False(string.IsNullOrEmpty(consentId));

        var form = new List<KeyValuePair<string, string>> { new("decision", "approve") };
        form.AddRange(scopeList.Select(scope => new KeyValuePair<string, string>("scope", scope)));
        using var consentReq = new HttpRequestMessage(HttpMethod.Post, $"/api/v1/oauth/consent/{consentId}")
        {
            Content = new FormUrlEncodedContent(form),
        };
        consentReq.Headers.Add("Cookie", authorize.Cookie);
        using var consentRes = await testBase.Client.SendAsync(consentReq);
        Assert.Equal(302, (int)consentRes.StatusCode);

        using var callbackReq = new HttpRequestMessage(HttpMethod.Get, consentRes.Headers.Location!.ToString());
        callbackReq.Headers.Add("Cookie", authorize.Cookie);
        using var callbackRes = await testBase.Client.SendAsync(callbackReq);
        Assert.Equal(302, (int)callbackRes.StatusCode);

        var code = QueryHelpers.ParseQuery(callbackRes.Headers.Location!.Query)["code"].ToString();
        Assert.False(string.IsNullOrEmpty(code));

        token.SetCode(code);
        await token.When正確兌換(clientId);
        Assert.Equal(200, (int)testBase.LastResponse!.StatusCode);
    }

    [When("以會員 Session Cookie 呼叫 PATCH 個人檔案 API 修改顯示名稱為 \"([^\"]*)\" 與職稱 \"([^\"]*)\"")]
    public async Task WhenCookiePatchProfile(string displayName, string jobTitle)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/member/profile")
        {
            Content = JsonContent.Create(new { displayName, jobTitle }),
        };
        request.Headers.Add("Cookie", authorize.Cookie);
        testBase.LastResponse = await testBase.Client.SendAsync(request);
    }

    [When("攜帶該 Access Token 呼叫 PATCH 個人檔案 API 修改顯示名稱為 \"([^\"]*)\" 與職稱 \"([^\"]*)\"")]
    public async Task WhenBearerPatchProfile(string displayName, string jobTitle)
    {
        using var request = new HttpRequestMessage(HttpMethod.Patch, "/api/v1/member/profile")
        {
            Content = JsonContent.Create(new { displayName, jobTitle }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        testBase.LastResponse = await testBase.Client.SendAsync(request);
    }

    [When("攜帶該 Access Token 呼叫 GET 個人檔案 API")]
    public async Task WhenBearerGetProfile()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        testBase.LastResponse = await testBase.Client.SendAsync(request);
    }

    [When("攜帶該 Access Token 呼叫 POST \"([^\"]*)\"")]
    public async Task WhenBearerPostEndpoint(string path)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path)
        {
            Content = JsonContent.Create(new { }),
        };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token.AccessToken);
        testBase.LastResponse = await testBase.Client.SendAsync(request);
    }

    [Then("回應的錯誤 Problem 類型應為 \"([^\"]*)\"")]
    public async Task ThenAssertProblemType(string expectedType)
    {
        var body = await testBase.LastResponse!.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Equal(expectedType, body.GetProperty("type").GetString());
    }

    [Then("以 Session Cookie 讀取個人檔案的顯示名稱應為 \"([^\"]*)\" 且職稱應為 \"([^\"]*)\"")]
    public async Task ThenAssertProfileDisplayNameAndJobTitle(string expectedDisplayName, string expectedJobTitle)
    {
        var profile = await this.GetProfileWithCookieAsync();
        Assert.Equal(expectedDisplayName, profile.GetProperty("displayName").GetString());
        Assert.Equal(expectedJobTitle, profile.GetProperty("jobTitle").GetString());
    }

    [Then("以 Session Cookie 讀取個人檔案的顯示名稱應為 \"([^\"]*)\" 且職稱應為空")]
    public async Task ThenAssertProfileDisplayNameAndEmptyJobTitle(string expectedDisplayName)
    {
        var profile = await this.GetProfileWithCookieAsync();
        Assert.Equal(expectedDisplayName, profile.GetProperty("displayName").GetString());
        Assert.True(
            !profile.TryGetProperty("jobTitle", out var jobTitle) || jobTitle.ValueKind == JsonValueKind.Null,
            $"預期職稱為空，實際為 {profile}");
    }

    private async Task<JsonElement> GetProfileWithCookieAsync()
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, "/api/v1/member/profile");
        request.Headers.Add("Cookie", authorize.Cookie);
        using var response = await testBase.Client.SendAsync(request);
        Assert.Equal(200, (int)response.StatusCode);
        return await response.Content.ReadFromJsonAsync<JsonElement>();
    }
}
