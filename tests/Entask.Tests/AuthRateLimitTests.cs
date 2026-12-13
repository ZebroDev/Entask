using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entask.Core;
using Entask.Core.Entities;
using Entask.Infrastructure.Data;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.DependencyInjection;

namespace Entask.Tests;

/// <summary>
/// 匿名認證端點的 per-IP 限流（H1，2026-12-12）。
///
/// 生產預設是 login 120／refresh 600（各自一個桶）；這一類用 `ConfigOverrides` 把名額壓到
/// 1～2，才不必在測試裡送 121／601 次請求。窗寬刻意拉長到 600 秒——token bucket 的補充週期
/// 是 `WindowSeconds / EffectiveSegments`，若沿用 60 秒，慢一點的測試會在送完名額之前
/// 就補回 token，讓「第 N+1 次」變成競態。
///
/// 每一支測試用**不同的 client IP**（`Fly-Client-Ip` ＋ 受信任 peer），所以桶的狀態不會
/// 跨測試污染；需要「同一 IP」的測試則在同一個測試內用完名額。
/// </summary>
public class AuthRateLimitTests : IClassFixture<AuthRateLimitTests.Fixture>
{
    private const string Password = "Password1!";

    /// <summary>
    /// 本類專用的 factory：**重置只在類別層級發生一次**（xUnit 建 fixture 時）。
    ///
    /// 不能沿用其他類別「每個測試建構子呼叫 `WithDbReset()`」的寫法：`_pendingReset`
    /// 是在 `ConfigureWebHost` 裡消費的，而 `WithWebHostBuilder` 疊出來的 derived host
    /// **也會再跑一次父層的 `ConfigureWebHost`**。第二支測試之後 fixture host 已建好、
    /// `CreateClient()` 不再建置，旗標於是留在 true，接著在 `Host(...)` 建 derived host
    /// 時才消費——那時 `CreateUserAsync()` 已經把使用者建好，DB 重置把它刪掉，登入就 401。
    /// </summary>
    public sealed class Fixture : ApiWebApplicationFactory
    {
        public Fixture() => WithDbReset();
    }

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _adminClient;

    public AuthRateLimitTests(Fixture factory)
    {
        _factory = factory;
        _adminClient = factory.CreateClient();
    }

    [Fact]
    public async Task Login_OverLimit_Returns429WithContractBodyAndRetryAfter()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 2, refreshPermit: 1000);
        var client = host.CreateClient();
        const string ip = "203.0.113.10";

        for (var i = 0; i < 2; i++)
        {
            var ok = await LoginAsync(client, ip, username);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        }

        var rejected = await LoginAsync(client, ip, username);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);

        // body 恰好是 `{code, message}`——與 `RateLimitTests` 同一份契約。
        var raw = await rejected.Content.ReadAsStringAsync();
        var code = ErrorCodes.RequestTooManyRequests;
        Assert.Equal($"{{\"code\":\"{code}\",\"message\":\"{ErrorMessages.For(code)}\"}}", raw);

        // `Retry-After` 由 `Program.cs` 的 `OnRejected` 統一套用；值的精確算術在
        // `RateLimitOptionsTests`／`RateLimitTests`，這裡只釘「auth 政策也有套到」。
        Assert.NotNull(rejected.Headers.RetryAfter);
    }

    [Fact]
    public async Task Refresh_OverLimit_Returns429()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 1000, refreshPermit: 2);
        var client = host.CreateClient();
        const string ip = "203.0.113.20";

        var login = await LoginAsync(client, ip, username);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var refreshToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken").GetString()!;

        for (var i = 0; i < 2; i++)
        {
            var ok = await RefreshAsync(client, ip, refreshToken);
            Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
            refreshToken = (await ok.Content.ReadFromJsonAsync<JsonElement>())
                .GetProperty("refreshToken").GetString()!;
        }

        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await RefreshAsync(client, ip, refreshToken)).StatusCode);
    }

    [Fact]
    public async Task LoginAndRefresh_HaveSeparateBuckets()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 1, refreshPermit: 1);
        var client = host.CreateClient();
        const string ip = "203.0.113.30";

        var login = await LoginAsync(client, ip, username);
        Assert.Equal(HttpStatusCode.OK, login.StatusCode);
        var refreshToken = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("refreshToken").GetString()!;

        // login 的桶已空；refresh 的桶還是滿的 ⇒ 兩個政策是分開的。
        // 如果兩者共用一個桶，下一行會拿到 429。
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await LoginAsync(client, ip, username)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await RefreshAsync(client, ip, refreshToken)).StatusCode);
    }

    [Fact]
    public async Task LogoutAndLogin_HaveSeparateBuckets()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 1, refreshPermit: 1000, logoutPermit: 1);
        var client = host.CreateClient();
        const string ip = "203.0.113.51";

        Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(client, ip)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LogoutAsync(client, ip)).StatusCode);

        // logout 的桶已空；login 的桶還是滿的 ⇒ 兩個政策分開。
        // 若 logout 誤掛 login 的政策，下一行會拿到 429。
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, ip, username)).StatusCode);
    }

    [Fact]
    public async Task DifferentIps_HaveSeparateBuckets()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 1, refreshPermit: 1000);
        var client = host.CreateClient();
        const string ipA = "203.0.113.40";
        const string ipB = "203.0.113.41";

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, ipA, username)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await LoginAsync(client, ipA, username)).StatusCode);

        // 分區若退化成常數（所有 IP 共用一個桶），這一格會拿到 429；其他每一支都照樣綠。
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, ipB, username)).StatusCode);
    }

    [Fact]
    public async Task PartitionCountOverride_IsApplied_TwoIpsInTheSameShardShareTheBucket()
    {
        var username = await CreateUserAsync();
        // 桶數壓到 2：`203.0.113.10`（FNV % 4096 = 2118）與 `203.0.113.30`（276）
        // 都是偶數 ⇒ 同一個 shard 0；`203.0.113.20`（2333）是奇數 ⇒ shard 1。
        var host = Host(loginPermit: 1, refreshPermit: 1000, partitionCount: 2);
        var client = host.CreateClient();

        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, "203.0.113.10", username)).StatusCode);

        // 不同 IP、同一個桶 ⇒ 第二個 IP 吃 429。
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await LoginAsync(client, "203.0.113.30", username)).StatusCode);

        // 另一個 shard 是獨立的桶 ⇒ 還有名額。
        // **這一格是設定有生效的判別點**：若 `AuthRateLimit:PartitionCount` 被忽略
        // （寫死 4096），`.10` 與 `.30` 是不同桶 ⇒ 上一行會拿到 200。
        Assert.Equal(HttpStatusCode.OK,
            (await LoginAsync(client, "203.0.113.20", username)).StatusCode);
    }

    [Fact]
    public async Task NullRemoteIp_FallsBackToSharedBucket()
    {
        var username = await CreateUserAsync();
        var host = Host(loginPermit: 1, refreshPermit: 1000, peer: null, forwarded: false);
        var client = host.CreateClient();

        // TestServer 的 peer 預設是 null；沒有 forwarded 標頭可供還原 ⇒ 分區鍵是
        // 常數 "unknown" ⇒ 兩次請求共用同一個桶。
        Assert.Equal(HttpStatusCode.OK, (await LoginAsync(client, ip: null, username)).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests,
            (await LoginAsync(client, ip: null, username)).StatusCode);
    }

    [Fact]
    public async Task Logout_OverLimit_Returns429WithRetryAfter()
    {
        var host = Host(loginPermit: 1000, refreshPermit: 1000, logoutPermit: 2);
        var client = host.CreateClient();
        const string ip = "203.0.113.50";

        // 不存在的 refresh token 也走同一個匿名端點（查無 ⇒ 204），而且每次都要查一次
        // `RefreshTokens.TokenHash`——這正是要限流的成本。
        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.NoContent, (await LogoutAsync(client, ip)).StatusCode);

        var rejected = await LogoutAsync(client, ip);
        Assert.Equal(HttpStatusCode.TooManyRequests, rejected.StatusCode);
        Assert.NotNull(rejected.Headers.RetryAfter);
    }

    [Fact]
    public async Task SignalRNegotiate_OverLimit_Returns429()
    {
        var host = Host(loginPermit: 1000, refreshPermit: 1000, signalRPermit: 2);
        var client = host.CreateClient();
        var token = await TestAuth.GetAdminTokenAsync(_factory, _adminClient);
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        const string ip = "203.0.113.60";

        for (var i = 0; i < 2; i++)
            Assert.Equal(HttpStatusCode.OK, (await NegotiateAsync(client, ip)).StatusCode);

        Assert.Equal(HttpStatusCode.TooManyRequests, (await NegotiateAsync(client, ip)).StatusCode);
    }

    /// <summary>
    /// 匿名 logout 的等值查詢要有索引（H1 收尾）。這支測的是**模型宣告**、不是資料庫實況
    /// ——索引真的進 DB 靠 migration（同 `ActivityPaginationTests` 的既有註記）。
    /// </summary>
    [Fact]
    public void RefreshToken_HasTokenHashIndex()
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();

        var entity = db.Model.FindEntityType(typeof(RefreshToken));
        Assert.NotNull(entity);
        var index = entity!.GetIndexes().Single(
            i => i.Properties.Select(p => p.Name).SequenceEqual(new[] { nameof(RefreshToken.TokenHash) }));
        // 非唯一是刻意的：logout 只做等值查詢，唯一性不是需求（unique 會讓任何
        // 未來的歷史列策略變成插入失敗）。複閱（2026-12-13）指出原本只驗「有索引」，
        // 把 unique 與 non-unique 混為一談。
        Assert.False(index.IsUnique);
    }

    /// <summary>
    /// 建一顆 derived host。`ConfigOverrides` **每次都要清空**（它是在建 host 的那一刻整份
    /// 讀走的）；`RemoteIpAddressOverride` 也必須在 `WithWebHostBuilder` 之前設，否則
    /// `RemoteIpStartupFilter` 不會被註冊。
    /// </summary>
    private WebApplicationFactory<Program> Host(
        int loginPermit,
        int refreshPermit,
        int partitionCount = 4096,
        IPAddress? peer = null,
        bool forwarded = true,
        int logoutPermit = 1000,
        int signalRPermit = 1000)
    {
        // forwarded 的測試需要一個受信任的 peer 才看得到 `Fly-Client-Ip`；
        // 明確傳 null 且 forwarded=false 的那一支要的是「peer 真的是 null」。
        _factory.RemoteIpAddressOverride = peer ?? (forwarded ? IPAddress.Loopback : null);
        _factory.ConfigOverrides.Clear();
        if (forwarded)
        {
            _factory.ConfigOverrides["ForwardedHeaders:Enabled"] = "true";
            _factory.ConfigOverrides["ForwardedHeaders:ForHeaderName"] = "Fly-Client-Ip";
            _factory.ConfigOverrides["ForwardedHeaders:TrustAllProxies"] = "true";
        }
        _factory.ConfigOverrides["AuthRateLimit:LoginPermitLimit"] = loginPermit.ToString();
        _factory.ConfigOverrides["AuthRateLimit:RefreshPermitLimit"] = refreshPermit.ToString();
        _factory.ConfigOverrides["AuthRateLimit:LogoutPermitLimit"] = logoutPermit.ToString();
        _factory.ConfigOverrides["AuthRateLimit:SignalRPermitLimit"] = signalRPermit.ToString();
        _factory.ConfigOverrides["AuthRateLimit:PartitionCount"] = partitionCount.ToString();
        // 拉長窗寬 ⇒ 補充週期變長，測試不會在送完名額之前被補回 token。
        _factory.ConfigOverrides["AuthRateLimit:WindowSeconds"] = "600";
        return _factory.WithWebHostBuilder(_ => { });
    }

    private async Task<string> CreateUserAsync()
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _adminClient);
        var username = $"auth-rl-{Guid.NewGuid():N}"[..20];
        _adminClient.DefaultRequestHeaders.Authorization = new("Bearer", adminToken);
        var created = await _adminClient.PostAsync("/api/auth/users",
            JsonContent.Create(new { username, password = Password, displayName = username }));
        Assert.Equal(HttpStatusCode.OK, created.StatusCode);
        return username;
    }

    private static async Task<HttpResponseMessage> LoginAsync(HttpClient client, string? ip, string username)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/login")
        {
            Content = JsonContent.Create(new { username, password = Password }),
        };
        if (ip is not null) request.Headers.Add("Fly-Client-Ip", ip);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> RefreshAsync(HttpClient client, string ip, string refreshToken)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/refresh")
        {
            Content = JsonContent.Create(new { refreshToken }),
        };
        request.Headers.Add("Fly-Client-Ip", ip);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> LogoutAsync(HttpClient client, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/auth/logout")
        {
            Content = JsonContent.Create(new { refreshToken = "not-a-real-token" }),
        };
        request.Headers.Add("Fly-Client-Ip", ip);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> NegotiateAsync(HttpClient client, string ip)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/hubs/collaboration/negotiate?negotiateVersion=1");
        request.Headers.Add("Fly-Client-Ip", ip);
        return await client.SendAsync(request);
    }
}
