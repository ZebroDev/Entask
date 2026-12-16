using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Entask.Core;
using Microsoft.Extensions.DependencyInjection;
using Entask.Infrastructure.Data;

namespace Entask.Tests;

/// <summary>
/// 1.0.16 審查（認證 null sibling 一次補齊）：
/// minimal API 的非 nullable 參考型別欄位在 JSON 顯式 null／缺欄位時仍會綁成 null，
/// 修法前 username（login／團隊指派）、refreshToken、currentPassword、建帳號 password
/// 分別會在 `FindByNameAsync`／`Hash`／`VerifyHashedPassword`／`CreateAsync` 拋例外回 500。
/// 這裡釘住每處都正規化後走既有失敗出口（401／400），沒有 500；
/// 並釘住「整個 body 是 JSON null」由框架回 400 的既有行為（回歸）。
/// </summary>
[Collection("ApiTests")]
public class AuthNullInputTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "nul_" + Guid.NewGuid().ToString("N")[..8];
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public AuthNullInputTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> AdminTokenAsync()
        => await TestAuth.GetAdminTokenAsync(_factory, _client);

    private async Task<string> CreateUserAndLoginAsync(string username)
    {
        var adminToken = await AdminTokenAsync();
        using (var createReq = new HttpRequestMessage(HttpMethod.Post, "/api/auth/users"))
        {
            createReq.Headers.Authorization = new("Bearer", adminToken);
            createReq.Content = JsonContent.Create(new
            {
                username,
                password = "Password1!",
                displayName = "null 正規化測試",
            });
            using var created = await _client.SendAsync(createReq);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        }

        using var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = "Password1!" }));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
    }

    private Task<HttpResponseMessage> SendJsonAsync(HttpMethod method, string url, string json,
        string? bearer = null)
    {
        var request = new HttpRequestMessage(method, url)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json"),
        };
        if (bearer is not null) request.Headers.Authorization = new("Bearer", bearer);
        return _client.SendAsync(request);
    }

    private static async Task AssertStatusCodeAsync(HttpResponseMessage response, HttpStatusCode expected)
    {
        if (response.StatusCode != expected)
            Assert.Fail($"expected {(int)expected}, got {(int)response.StatusCode}: " +
                        await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task Login_NullOrMissingUsername_ReturnsSame401AsUnknownUser()
    {
        var unknownJson = JsonSerializer.Serialize(new { username = $"{Prefix}_nobody", password = "Password1!" });
        var nullJson = """{"username":null,"password":"Password1!"}""";
        var missingJson = """{"password":"Password1!"}""";

        using var unknown = await SendJsonAsync(HttpMethod.Post, "/api/auth/login", unknownJson);
        using var nullUsername = await SendJsonAsync(HttpMethod.Post, "/api/auth/login", nullJson);
        using var missingUsername = await SendJsonAsync(HttpMethod.Post, "/api/auth/login", missingJson);

        await AssertStatusCodeAsync(unknown, HttpStatusCode.Unauthorized);
        await AssertStatusCodeAsync(nullUsername, HttpStatusCode.Unauthorized);
        await AssertStatusCodeAsync(missingUsername, HttpStatusCode.Unauthorized);
        var expectedBody = await unknown.Content.ReadAsStringAsync();
        Assert.Equal(expectedBody, await nullUsername.Content.ReadAsStringAsync());
        Assert.Equal(expectedBody, await missingUsername.Content.ReadAsStringAsync());
        Assert.Equal(ErrorCodes.AuthInvalidCredentials, await ErrorBody.CodeOfAsync(nullUsername));
        Assert.Equal(ErrorCodes.AuthInvalidCredentials, await ErrorBody.CodeOfAsync(missingUsername));
    }

    [Fact]
    public async Task Refresh_NullOrMissingToken_Returns401SessionInvalid()
    {
        using var invalid = await SendJsonAsync(HttpMethod.Post, "/api/auth/refresh",
            """{"refreshToken":"not-a-real-token"}""");
        using var nullToken = await SendJsonAsync(HttpMethod.Post, "/api/auth/refresh",
            """{"refreshToken":null}""");
        using var missing = await SendJsonAsync(HttpMethod.Post, "/api/auth/refresh", """{}""");

        await AssertStatusCodeAsync(invalid, HttpStatusCode.Unauthorized);
        await AssertStatusCodeAsync(nullToken, HttpStatusCode.Unauthorized);
        await AssertStatusCodeAsync(missing, HttpStatusCode.Unauthorized);
        var expectedBody = await invalid.Content.ReadAsStringAsync();
        Assert.Equal(expectedBody, await nullToken.Content.ReadAsStringAsync());
        Assert.Equal(expectedBody, await missing.Content.ReadAsStringAsync());
        Assert.Equal(ErrorCodes.AuthSessionInvalid, await ErrorBody.CodeOfAsync(nullToken));
        Assert.Equal(ErrorCodes.AuthSessionInvalid, await ErrorBody.CodeOfAsync(missing));
    }

    [Fact]
    public async Task ChangePassword_NullOrMissingCurrentPassword_Returns400PasswordMismatch()
    {
        var token = await CreateUserAndLoginAsync($"{Prefix}_chgpw");

        using var nullCurrent = await SendJsonAsync(HttpMethod.Put, "/api/me/password",
            """{"currentPassword":null,"newPassword":"Password2!"}""", token);
        using var missingCurrent = await SendJsonAsync(HttpMethod.Put, "/api/me/password",
            """{"newPassword":"Password2!"}""", token);

        await AssertStatusCodeAsync(nullCurrent, HttpStatusCode.BadRequest);
        await AssertStatusCodeAsync(missingCurrent, HttpStatusCode.BadRequest);
        Assert.Equal(ErrorCodes.IdentityPasswordMismatch, await ErrorBody.CodeOfAsync(nullCurrent));
        Assert.Equal(ErrorCodes.IdentityPasswordMismatch, await ErrorBody.CodeOfAsync(missingCurrent));
        Assert.Equal(
            await nullCurrent.Content.ReadAsStringAsync(),
            await missingCurrent.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task CreateUser_NullOrMissingPassword_Returns400PasswordValidationError()
    {
        var adminToken = await AdminTokenAsync();
        var usernameNull = $"{Prefix}_create_null";
        var usernameMissing = $"{Prefix}_create_missing";
        var nullJson = JsonSerializer.Serialize(new
        {
            username = usernameNull,
            password = (string?)null,
            displayName = "null 密碼",
        });
        var missingJson = JsonSerializer.Serialize(new
        {
            username = usernameMissing,
            displayName = "缺密碼",
        });

        using var nullPassword = await SendJsonAsync(HttpMethod.Post, "/api/auth/users", nullJson, adminToken);
        using var missingPassword = await SendJsonAsync(HttpMethod.Post, "/api/auth/users", missingJson, adminToken);

        await AssertStatusCodeAsync(nullPassword, HttpStatusCode.BadRequest);
        await AssertStatusCodeAsync(missingPassword, HttpStatusCode.BadRequest);
        Assert.Equal(ErrorCodes.IdentityPasswordTooShort, await ErrorBody.CodeOfAsync(nullPassword));
        Assert.Equal(ErrorCodes.IdentityPasswordTooShort, await ErrorBody.CodeOfAsync(missingPassword));
        Assert.Equal(
            await nullPassword.Content.ReadAsStringAsync(),
            await missingPassword.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task AssignTeamMember_NullOrMissingUsername_ReturnsSameGeneric400AsUnknownUser()
    {
        var adminToken = await AdminTokenAsync();
        string teamId;
        Guid systemRoleId;
        using (var createTeam = new HttpRequestMessage(HttpMethod.Post, "/api/teams"))
        {
            createTeam.Headers.Authorization = new("Bearer", adminToken);
            createTeam.Content = JsonContent.Create(new { name = $"{Prefix}-team" });
            using var teamResp = await _client.SendAsync(createTeam);
            await AssertStatusCodeAsync(teamResp, HttpStatusCode.OK);
            teamId = (await teamResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        }
        using (var scope = _factory.Services.CreateScope())
            systemRoleId = scope.ServiceProvider.GetRequiredService<EntaskDbContext>()
                .Roles.First(r => r.TeamId == null).Id;

        var roleIds = JsonSerializer.Serialize(new[] { systemRoleId });
        var unknownJson = $$"""{"username":"{{Prefix}}_nobody","roleIds":{{roleIds}}}""";
        var nullJson = $$"""{"username":null,"roleIds":{{roleIds}}}""";
        var missingJson = $$"""{"roleIds":{{roleIds}}}""";
        var url = $"/api/teams/{teamId}/members";

        using var unknown = await SendJsonAsync(HttpMethod.Put, url, unknownJson, adminToken);
        using var nullUsername = await SendJsonAsync(HttpMethod.Put, url, nullJson, adminToken);
        using var missingUsername = await SendJsonAsync(HttpMethod.Put, url, missingJson, adminToken);

        await AssertStatusCodeAsync(unknown, HttpStatusCode.BadRequest);
        await AssertStatusCodeAsync(nullUsername, HttpStatusCode.BadRequest);
        await AssertStatusCodeAsync(missingUsername, HttpStatusCode.BadRequest);
        Assert.Equal(ErrorCodes.RequestInvalid, await ErrorBody.CodeOfAsync(nullUsername));
        Assert.Equal(ErrorCodes.RequestInvalid, await ErrorBody.CodeOfAsync(missingUsername));
        var expectedBody = await unknown.Content.ReadAsStringAsync();
        Assert.Equal(expectedBody, await nullUsername.Content.ReadAsStringAsync());
        Assert.Equal(expectedBody, await missingUsername.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task LiteralNullJsonBody_OnAuthAndTeamEndpoints_Returns400Not500()
    {
        const string nullBody = "null";
        var adminToken = await AdminTokenAsync();
        var userToken = await CreateUserAndLoginAsync($"{Prefix}_body");

        string teamId;
        using (var createTeam = new HttpRequestMessage(HttpMethod.Post, "/api/teams"))
        {
            createTeam.Headers.Authorization = new("Bearer", adminToken);
            createTeam.Content = JsonContent.Create(new { name = $"{Prefix}-body-team" });
            using var teamResp = await _client.SendAsync(createTeam);
            await AssertStatusCodeAsync(teamResp, HttpStatusCode.OK);
            teamId = (await teamResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        }

        var targets = new (HttpMethod Method, string Url, string? Token)[]
        {
            (HttpMethod.Post, "/api/auth/login", null),
            (HttpMethod.Post, "/api/auth/refresh", null),
            (HttpMethod.Post, "/api/auth/logout", null),
            (HttpMethod.Post, "/api/auth/users", adminToken),
            (HttpMethod.Put, "/api/me/password", userToken),
            (HttpMethod.Put, $"/api/teams/{teamId}/members", adminToken),
        };

        foreach (var (method, url, token) in targets)
        {
            using var response = await SendJsonAsync(method, url, nullBody, token);
            await AssertStatusCodeAsync(response, HttpStatusCode.BadRequest);
        }
    }
}
