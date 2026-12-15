using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Entask.Core;

namespace Entask.Tests;

/// <summary>
/// 1.0.15 審查 Low（登入狀態碼 oracle）：`LoginRequest.Password` 是 non-nullable reference type，
/// 但 System.Text.Json 對「缺欄位」與「顯式 null」都送得到 handler（`null`）。
/// 修法前：不存在帳號走 `LoginTimingEqualizer.Equalize`（`password ?? string.Empty`）⇒ 401；
/// 存在帳號走 `CheckPasswordAsync(user, null)` ⇒ PasswordHasher 拋例外 ⇒ 500。
/// 兩種帳號的狀態碼因此分得開。修法後一律在進 handler 時正規化為空字串，兩者都回 401
/// 且 body 逐位元相同。
/// </summary>
[Collection("ApiTests")]
public class LoginPasswordNormalizationTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "lpn_" + Guid.NewGuid().ToString("N")[..8];
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public LoginPasswordNormalizationTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task CreateUserAsync(string username)
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", adminToken);
        var created = await _client.PostAsync("/api/auth/users", JsonContent.Create(new
        {
            username,
            password = "Password1!",
            displayName = "登入正規化測試",
        }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        _client.DefaultRequestHeaders.Authorization = null;
    }

    private Task<HttpResponseMessage> SendLoginJsonAsync(string json)
        => _client.PostAsync("/api/auth/login",
            new StringContent(json, Encoding.UTF8, "application/json"));

    private static async Task<string> AssertInvalidCredentialsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        var raw = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(raw);
        Assert.Equal(ErrorCodes.AuthInvalidCredentials, doc.RootElement.GetProperty("code").GetString());
        return raw;
    }

    [Fact]
    public async Task NullPassword_UnknownAndExistingAccounts_ReturnIdentical401()
    {
        var existing = $"{Prefix}_null_existing";
        await CreateUserAsync(existing);

        var unknownJson = JsonSerializer.Serialize(new { username = $"{Prefix}_null_unknown", password = (string?)null });
        var existingJson = JsonSerializer.Serialize(new { username = existing, password = (string?)null });

        using var unknownResponse = await SendLoginJsonAsync(unknownJson);
        using var existingResponse = await SendLoginJsonAsync(existingJson);

        var unknownBody = await AssertInvalidCredentialsAsync(unknownResponse);
        var existingBody = await AssertInvalidCredentialsAsync(existingResponse);
        Assert.Equal(unknownBody, existingBody);
    }

    [Fact]
    public async Task MissingPasswordField_UnknownAndExistingAccounts_ReturnIdentical401()
    {
        var existing = $"{Prefix}_missing_existing";
        await CreateUserAsync(existing);

        var unknownJson = JsonSerializer.Serialize(new { username = $"{Prefix}_missing_unknown" });
        var existingJson = JsonSerializer.Serialize(new { username = existing });

        using var unknownResponse = await SendLoginJsonAsync(unknownJson);
        using var existingResponse = await SendLoginJsonAsync(existingJson);

        var unknownBody = await AssertInvalidCredentialsAsync(unknownResponse);
        var existingBody = await AssertInvalidCredentialsAsync(existingResponse);
        Assert.Equal(unknownBody, existingBody);
    }
}
