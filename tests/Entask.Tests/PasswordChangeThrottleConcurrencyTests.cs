using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entask.Api.Security;

namespace Entask.Tests;

/// <summary>
/// 1.0.15 審查 Low（N19 併發突刺）：端點原本是「先 IsBlocked → 再 ChangePasswordAsync →
/// 最後才 RecordFailure」；第一個 await 之前所有併發請求都通過 IsBlocked，於是同一窗內
/// 可以同時做出遠超過 5 次密碼驗證。修法是在同一個 per-user 序列化區段內檢查額度、
/// 驗證、記錄失敗；併發請求排隊後看到的是已更新的計數，第 6 個起直接 429。
/// 這裡直接用 CountingPasswordHasher 釘「驗證次數」本身，而不是只看回應碼。
/// </summary>
[Collection("ApiTests")]
public class PasswordChangeThrottleConcurrencyTests : IClassFixture<CountingHasherApiFactory>
{
    private static readonly string Prefix = "pwc_" + Guid.NewGuid().ToString("N")[..8];
    private readonly CountingHasherApiFactory _factory;
    private readonly HttpClient _client;

    public PasswordChangeThrottleConcurrencyTests(CountingHasherApiFactory factory)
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
            displayName = "併發限流測試",
        }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        _client.DefaultRequestHeaders.Authorization = null;

        var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = "Password1!" }));
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        return (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
    }

    private Task<HttpResponseMessage> ChangePasswordAsync(string accessToken, string currentPassword)
    {
        var request = new HttpRequestMessage(HttpMethod.Put, "/api/me/password")
        {
            Content = JsonContent.Create(new { currentPassword, newPassword = "Password2!" }),
        };
        request.Headers.Authorization = new("Bearer", accessToken);
        return _client.SendAsync(request);
    }

    [Fact]
    public async Task ConcurrentWrongPasswordRequests_AtMostFiveVerifications()
    {
        var token = await CreateUserAndLoginAsync($"{Prefix}_burst");
        _factory.Hasher.Reset();

        const int attempts = 12;
        var responses = await Task.WhenAll(
            Enumerable.Range(0, attempts).Select(_ => ChangePasswordAsync(token, "WrongPass1!")));
        try
        {
            Assert.Equal(PasswordChangeThrottle.MaxFailures, _factory.Hasher.VerifyCalls);
            Assert.Equal(PasswordChangeThrottle.MaxFailures,
                responses.Count(r => r.StatusCode == HttpStatusCode.BadRequest));
            Assert.Equal(attempts - PasswordChangeThrottle.MaxFailures,
                responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
            foreach (var throttled in responses.Where(r => r.StatusCode == HttpStatusCode.TooManyRequests))
                Assert.NotNull(throttled.Headers.RetryAfter);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }
}
