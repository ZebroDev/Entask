using System.Net;
using System.Net.Http.Json;
using Entask.Infrastructure.Data;
using Entask.Identity.Models;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace Entask.Tests;

/// <summary>
/// 把 Identity 的密碼雜湊器換成可計數的委派版本。用途：證明登入的早退路徑
/// （帳號不存在／已鎖定／已停用）**也**做了一次密碼驗證——沒有這層，時序差就是
/// 帳號存在性的 oracle。計數只是觀測；實際雜湊仍由內部的 PasswordHasher 完成。
/// </summary>
public sealed class CountingPasswordHasher : IPasswordHasher<ApplicationUser>
{
    private sealed class Counter
    {
        public int Value;
    }

    private readonly PasswordHasher<ApplicationUser> _inner = new();
    private readonly System.Collections.Concurrent.ConcurrentDictionary<Guid, Counter> _verifyByUser = new();
    private int _hashCalls;
    private int _verifyCalls;

    public int HashCalls => Volatile.Read(ref _hashCalls);
    public int VerifyCalls => Volatile.Read(ref _verifyCalls);

    /// <summary>
    /// 以使用者 Id 分開的驗證次數。LoginTimingEqualizer 的 dummy 驗證用的是
    /// `new ApplicationUser()`（Id = Guid.Empty），可以與真實帳號分開。
    /// </summary>
    public int VerifyCallsFor(Guid userId)
        => _verifyByUser.TryGetValue(userId, out var counter) ? Volatile.Read(ref counter.Value) : 0;

    public void Reset()
    {
        Interlocked.Exchange(ref _hashCalls, 0);
        Interlocked.Exchange(ref _verifyCalls, 0);
        _verifyByUser.Clear();
    }

    public string HashPassword(ApplicationUser user, string password)
    {
        Interlocked.Increment(ref _hashCalls);
        return _inner.HashPassword(user, password);
    }

    public PasswordVerificationResult VerifyHashedPassword(
        ApplicationUser user, string hashedPassword, string providedPassword)
    {
        Interlocked.Increment(ref _verifyCalls);
        var counter = _verifyByUser.GetOrAdd(user.Id, _ => new Counter());
        Interlocked.Increment(ref counter.Value);
        return _inner.VerifyHashedPassword(user, hashedPassword, providedPassword);
    }
}

public sealed class CountingHasherApiFactory : ApiWebApplicationFactory
{
    public CountingPasswordHasher Hasher { get; } = new();

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);
        builder.ConfigureServices(services =>
        {
            services.RemoveAll<IPasswordHasher<ApplicationUser>>();
            services.AddSingleton<IPasswordHasher<ApplicationUser>>(Hasher);
        });
    }
}

/// <summary>
/// 外部審查（舊 M6 同族，2026-12-13 補）：登入的失敗路徑原本在 PBKDF2 之前就 return，
/// 回應時間可以區分「帳號不存在」（不做雜湊）與「密碼錯誤」（做一次雜湊）。
/// 修法是在所有早退路徑前叫用同一個 hasher 驗一次 dummy hash；這裡釘住「每一條路徑
/// 恰好付一次 Verify 成本」，而不是去量時間（時間斷言在 CI 上不穩定）。
/// </summary>
[Collection("ApiTests")]
public class LoginTimingTests : IClassFixture<CountingHasherApiFactory>
{
    private readonly CountingHasherApiFactory _factory;
    private readonly HttpClient _client;

    public LoginTimingTests(CountingHasherApiFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private Task<HttpResponseMessage> LoginAsync(string username, string password)
        => _client.PostAsync("/api/auth/login", JsonContent.Create(new { username, password }));

    private async Task CreateUserAsync(string username)
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", adminToken);
        var created = await _client.PostAsync("/api/auth/users", JsonContent.Create(new
        {
            username,
            password = "Password1!",
            displayName = "時序測試",
        }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        _client.DefaultRequestHeaders.Authorization = null;
    }

    [Fact]
    public async Task UnknownUser_PaysOnePasswordVerification()
    {
        _factory.Hasher.Reset();

        using var response = await LoginAsync("timing-nobody", "Password1!");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, _factory.Hasher.VerifyCalls);
    }

    [Fact]
    public async Task NullPassword_UnknownAndExisting_BothPayOnePasswordVerification()
    {
        await CreateUserAsync("timing-null");

        _factory.Hasher.Reset();
        using (var unknown = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username = "timing-null-nobody", password = (string?)null })))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, unknown.StatusCode);
            Assert.Equal(1, _factory.Hasher.VerifyCalls);
        }

        _factory.Hasher.Reset();
        using (var existing = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username = "timing-null", password = (string?)null })))
        {
            Assert.Equal(HttpStatusCode.Unauthorized, existing.StatusCode);
            Assert.Equal(1, _factory.Hasher.VerifyCalls);
        }
    }

    [Fact]
    public async Task WrongPassword_PaysOnePasswordVerification()
    {
        await CreateUserAsync("timing-wrong");
        _factory.Hasher.Reset();

        using var response = await LoginAsync("timing-wrong", "WrongPass1!");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, _factory.Hasher.VerifyCalls);
    }

    [Fact]
    public async Task LockedUser_PaysOnePasswordVerification()
    {
        await CreateUserAsync("timing-locked");
        for (var i = 0; i < 5; i++)
        {
            using var _ = await LoginAsync("timing-locked", "WrongPass1!");
        }

        _factory.Hasher.Reset();
        using var response = await LoginAsync("timing-locked", "Password1!");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, _factory.Hasher.VerifyCalls);
    }

    [Fact]
    public async Task DeactivatedUser_PaysOnePasswordVerification()
    {
        await CreateUserAsync("timing-deactivated");

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            var user = await db.Users.FirstAsync(u => u.UserName == "timing-deactivated");
            user.DeactivatedAt = DateTime.UtcNow;
            await db.SaveChangesAsync();
        }

        _factory.Hasher.Reset();
        using var response = await LoginAsync("timing-deactivated", "Password1!");

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
        Assert.Equal(1, _factory.Hasher.VerifyCalls);
    }
}
