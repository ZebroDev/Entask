using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entask.Core;

namespace Entask.Tests;

/// <summary>
/// 外部安全審查 N19（2026-12-13）：`PUT /api/me/password` 原本沒有任何失敗次數限制，
/// 拿到 access token 的人可以無限猜現行密碼。裁定的形狀是 **5 次失敗／15 分鐘、
/// per-user、429、成功歸零、不鎖帳號**（不碰 Identity 的 AccessFailedCount）。
///
/// 這裡只釘端點行為；視窗過期／per-user 隔離由 `PasswordChangeThrottleUnitTests` 以
/// 可控制的 TimeProvider 釘住（端點用真實時鐘，15 分鐘的等待不適合放進整合測試）。
/// </summary>
[Collection("ApiTests")]
public class PasswordChangeThrottleEndpointTests : IClassFixture<ApiWebApplicationFactory>
{
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public PasswordChangeThrottleEndpointTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> CreateUserAndLoginAsync(string username)
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", adminToken);
        var created = await _client.PostAsync("/api/auth/users", JsonContent.Create(new
        {
            username,
            password = "Password1!",
            displayName = "失敗限流測試",
        }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        _client.DefaultRequestHeaders.Authorization = null;

        var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = "Password1!" }));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
    }

    private Task<HttpResponseMessage> ChangePasswordAsync(string accessToken, string currentPassword,
        string newPassword = "Password2!")
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/me/password")
        {
            Content = JsonContent.Create(new { currentPassword, newPassword }),
        };
        request.Headers.Authorization = new("Bearer", accessToken);
        // 呼叫端負責 Dispose——429 那一支要讀 Retry-After。
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task SixthAttempt_AfterFiveWrongCurrentPasswords_Returns429()
    {
        var token = await CreateUserAndLoginAsync("pw-throttle-block");

        for (var i = 0; i < 5; i++)
        {
            using var failure = await ChangePasswordAsync(token, "WrongPass1!");
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }

        using var sixth = await ChangePasswordAsync(token, "Password1!");
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.StatusCode);
        Assert.Equal(ErrorCodes.RequestTooManyRequests, await ErrorBody.CodeOfAsync(sixth));
        Assert.NotNull(sixth.Headers.RetryAfter);
    }

    [Fact]
    public async Task SuccessfulChange_ResetsFailureCounter()
    {
        var token = await CreateUserAndLoginAsync("pw-throttle-reset");

        for (var i = 0; i < 4; i++)
        {
            using var failure = await ChangePasswordAsync(token, "WrongPass1!");
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }

        using (var success = await ChangePasswordAsync(token, "Password1!", "Password2!"))
            Assert.Equal(HttpStatusCode.OK, success.StatusCode);

        // 成功一次歸零：兩個錯的仍是 400。若沒有歸零，第二個就是第 6 次 ⇒ 429。
        for (var i = 0; i < 2; i++)
        {
            using var failure = await ChangePasswordAsync(token, "WrongPass1!");
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }
    }

    [Fact]
    public async Task BlockedUser_DoesNotBlockAnotherUser()
    {
        var blocked = await CreateUserAndLoginAsync("pw-throttle-a");
        var unaffected = await CreateUserAndLoginAsync("pw-throttle-b");

        for (var i = 0; i < 5; i++)
        {
            using var failure = await ChangePasswordAsync(blocked, "WrongPass1!");
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
        }

        using var stillAllowed = await ChangePasswordAsync(unaffected, "WrongPass1!");
        Assert.Equal(HttpStatusCode.BadRequest, stillAllowed.StatusCode);
    }
}
