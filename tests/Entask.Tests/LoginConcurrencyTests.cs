using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Entask.Infrastructure.Data;

namespace Entask.Tests;

/// <summary>
/// 1.0.16 審查：登入的 lockout 檢查與失敗計數之間隔著 await（FindByNameAsync／
/// AccessFailedAsync），併發 burst 可以在鎖定生效前做出超過 5 次密碼驗證。
/// 修法：以正規化 username 為鍵的 per-account 序列化租約包住整段登入處理。
/// 這裡直接用 CountingPasswordHasher 的 per-user 計數釘「真實密碼驗證恰 5 次」
/// （LoginTimingEqualizer 的 dummy 驗證用 Guid.Empty 的暫時使用者，不計入）。
/// </summary>
[Collection("ApiTests")]
public class LoginConcurrencyTests : IClassFixture<CountingHasherApiFactory>
{
    private static readonly string Prefix = "lgc_" + Guid.NewGuid().ToString("N")[..8];
    private readonly CountingHasherApiFactory _factory;
    private readonly HttpClient _client;

    public LoginConcurrencyTests(CountingHasherApiFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<Guid> CreateUserAsync(string username)
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/users")
        {
            Content = JsonContent.Create(new
            {
                username,
                password = "Password1!",
                displayName = "登入併發測試",
            }),
        };
        request.Headers.Authorization = new("Bearer", adminToken);
        using var created = await _client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        return await db.Users.Where(u => u.UserName == username).Select(u => u.Id).SingleAsync();
    }

    private Task<HttpResponseMessage> LoginAsync(string username, string password)
        => _client.PostAsync("/api/auth/login", JsonContent.Create(new { username, password }));

    [Fact]
    public async Task ConcurrentWrongPasswordLogins_AtMostFiveRealVerifications_AndAccountLocks()
    {
        var username = $"{Prefix}_burst";
        var userId = await CreateUserAsync(username);
        _factory.Hasher.Reset();

        const int attempts = 12;
        // 大小寫交錯：租約鍵必須是正規化後的 username，否則會被拆成兩個鎖、各放行 5 次。
        var responses = await Task.WhenAll(
            Enumerable.Range(0, attempts).Select(i =>
                LoginAsync(i % 2 == 0 ? username : username.ToUpperInvariant(), "WrongPass1!")));
        try
        {
            foreach (var response in responses)
                Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);

            Assert.Equal(5, _factory.Hasher.VerifyCallsFor(userId));

            // burst 之後帳號已鎖定：即使密碼正確也被拒。
            using var correct = await LoginAsync(username, "Password1!");
            Assert.Equal(HttpStatusCode.Unauthorized, correct.StatusCode);
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }
    }
}
