using System.Net;
using Entask.Api.Options;
using Microsoft.AspNetCore.Http;

namespace Entask.Tests;

/// <summary>
/// 匿名認證限流的**純算術**（<see cref="AuthRateLimitOptions"/> 的推導與
/// <see cref="AuthRateLimitPolicy.ShardIndex"/> 的分區）。不需要 host、不需要 DB。
///
/// 契約測試（`AuthRateLimitTests`）只看得到「429 有沒有出現」；它們分不出
/// 「桶數是 4096」與「桶數是常數」在雜湊層面的差別（兩者都可能讓兩個測試 IP 撞桶），
/// 也看不到除不盡的設定會把有效速率壓低。這一類補上那一半。
/// </summary>
public class AuthRateLimitOptionsTests
{
    [Fact]
    public void Defaults_AreTheDocumentedProductionValues()
    {
        var options = new AuthRateLimitOptions();

        // 這兩格是按「一個公司共用出口 IP」的規模抓的，不是按單一使用者：
        // login 120／分讓 100 人同時上班也過得去；refresh 600／分讓數百人同時到期
        // 不會卡。真正擋猜密碼的是 per-account lockout（5 次錯鎖 15 分鐘）。
        Assert.Equal(120, options.LoginPermitLimit);
        Assert.Equal(600, options.RefreshPermitLimit);
        // H1 收尾：logout 掛寬鬆桶；M8：hub 的 negotiate 用與 refresh 同級的 600。
        Assert.Equal(120, options.LogoutPermitLimit);
        Assert.Equal(600, options.SignalRPermitLimit);
        Assert.Equal(60, options.WindowSeconds);
        Assert.Equal(6, options.SegmentsPerWindow);
        Assert.Equal(4096, options.PartitionCount);
    }

    [Fact]
    public void Normalized_NonPositiveValues_FallBackToDefaults()
    {
        var normalized = new AuthRateLimitOptions
        {
            LoginPermitLimit = 0,
            RefreshPermitLimit = -1,
            LogoutPermitLimit = 0,
            SignalRPermitLimit = -1,
            WindowSeconds = 0,
            SegmentsPerWindow = -2,
            PartitionCount = 0,
        }.Normalized();

        Assert.Equal(120, normalized.LoginPermitLimit);
        Assert.Equal(600, normalized.RefreshPermitLimit);
        Assert.Equal(120, normalized.LogoutPermitLimit);
        Assert.Equal(600, normalized.SignalRPermitLimit);
        Assert.Equal(60, normalized.WindowSeconds);
        Assert.Equal(6, normalized.SegmentsPerWindow);
        Assert.Equal(4096, normalized.PartitionCount);
    }

    [Fact]
    public void Normalized_PartitionCountAboveTheMemoryCap_IsClamped()
    {
        // `PartitionCount` 是記憶體上界，不是精度旋鈕；沒有上界時「固定桶數」可以被
        // 一個筆誤（或惡意設定）拿掉。上界本身的數值不重要，重要的是它存在且可測。
        var normalized = new AuthRateLimitOptions { PartitionCount = 1_000_000 }.Normalized();

        Assert.Equal(AuthRateLimitOptions.MaxPartitionCount, normalized.PartitionCount);
    }

    [Fact]
    public void LoginLimits_DeriveTokensAndPeriodFromTheSharedArithmetic()
    {
        // 120 ÷ 6 整除 ⇒ 每 10 秒 20 個 ⇒ 有效速率 120／分。
        var limits = new AuthRateLimitOptions().LoginLimits();

        Assert.Equal(120, limits.PermitLimit);
        Assert.Equal(20, limits.TokensPerPeriod);
        Assert.Equal(TimeSpan.FromSeconds(10), limits.ReplenishmentPeriod);
    }

    [Fact]
    public void RefreshLimits_DeriveTokensAndPeriodFromTheSharedArithmetic()
    {
        // 600 ÷ 6 整除 ⇒ 每 10 秒 100 個 ⇒ 恰好 600／分。
        var limits = new AuthRateLimitOptions().RefreshLimits();

        Assert.Equal(600, limits.PermitLimit);
        Assert.Equal(100, limits.TokensPerPeriod);
        Assert.Equal(TimeSpan.FromSeconds(10), limits.ReplenishmentPeriod);
    }

    [Fact]
    public void LogoutLimits_DeriveTokensAndPeriodFromTheSharedArithmetic()
    {
        // 刻意給一個與 login 預設不同的值：若 `LogoutLimits()` 哪天誤回 `LoginLimits()`，
        // 兩者的預設同為 120 ⇒ 用預設值寫的斷言分不出來（複閱，2026-12-13）。
        var limits = new AuthRateLimitOptions { LoginPermitLimit = 120, LogoutPermitLimit = 60 }.LogoutLimits();

        Assert.Equal(60, limits.PermitLimit);
        Assert.Equal(10, limits.TokensPerPeriod);   // 60 ÷ 6 ⇒ 每 10 秒 10 個
        Assert.Equal(TimeSpan.FromSeconds(10), limits.ReplenishmentPeriod);
    }

    [Fact]
    public void SignalRLimits_DeriveTokensAndPeriodFromTheSharedArithmetic()
    {
        // 同上一條：值必須與 refresh 的預設（600）不同，否則誤回 `RefreshLimits()` 也綠。
        var limits = new AuthRateLimitOptions { RefreshPermitLimit = 600, SignalRPermitLimit = 300 }.SignalRLimits();

        Assert.Equal(300, limits.PermitLimit);
        Assert.Equal(50, limits.TokensPerPeriod);    // 300 ÷ 6 ⇒ 每 10 秒 50 個
        Assert.Equal(TimeSpan.FromSeconds(10), limits.ReplenishmentPeriod);
    }

    [Fact]
    public void ShardIndex_IsStable_AndKeepsTheTwoTestIpsInDifferentBuckets()
    {
        // 這兩個值同時釘住三件事：FNV-1a 的實作、4096 的模數、以及
        // `AuthRateLimitTests.DifferentIps_HaveSeparateBuckets` 的前提（兩者不撞桶）。
        Assert.Equal(2315, AuthRateLimitPolicy.ShardIndex("203.0.113.40", 4096));
        Assert.Equal(1912, AuthRateLimitPolicy.ShardIndex("203.0.113.41", 4096));
    }

    [Fact]
    public void ShardIndex_IsInRangeForEveryInput()
    {
        foreach (var ip in new[] { "203.0.113.40", "2001:db8::1", "unknown", "" })
        {
            var shard = AuthRateLimitPolicy.ShardIndex(ip, 97);
            Assert.InRange(shard, 0, 96);
        }
    }

    [Fact]
    public void ShardIndex_NonPositivePartitionCount_DegradesToTheSingleSharedBucket()
    {
        // 尚未正規化的設定不得讓請求路徑拋例外；退化方向是「全部共用一個桶」＝更嚴格。
        Assert.Equal(0, AuthRateLimitPolicy.ShardIndex("203.0.113.40", 0));
        Assert.Equal(0, AuthRateLimitPolicy.ShardIndex("203.0.113.40", -5));
    }

    [Fact]
    public void PartitionKey_UsesRemoteIp_AndFallsBackToUnknownWhenItIsNull()
    {
        var withIp = new DefaultHttpContext();
        withIp.Connection.RemoteIpAddress = IPAddress.Parse("203.0.113.40");
        Assert.Equal(2315, AuthRateLimitPolicy.PartitionKey(withIp, 4096));

        // TestServer 的預設 peer 是 null；沒有 forwarded 標頭可還原 ⇒ 常數桶。
        var withoutIp = new DefaultHttpContext();
        Assert.Equal(
            AuthRateLimitPolicy.ShardIndex("unknown", 4096),
            AuthRateLimitPolicy.PartitionKey(withoutIp, 4096));
    }

    [Fact]
    public void NormalizeAddress_Ipv6_IsAggregatedToTheSlash64()
    {
        // 一個訂閱者通常握有一整個 /64；隱私位址會在同一個 /64 內輪換。
        // 用完整位址當雜湊輸入 ⇒ 一個 /64 就能覆蓋全部桶（4096 倍的 burst）。
        var first = IPAddress.Parse("2001:db8:1:2:aaaa:bbbb:cccc:dddd");
        var second = IPAddress.Parse("2001:db8:1:2:1111:2222:3333:4444");
        var otherSlash64 = IPAddress.Parse("2001:db8:1:3:aaaa:bbbb:cccc:dddd");

        Assert.Equal("2001:db8:1:2::", AuthRateLimitPolicy.NormalizeAddress(first));
        Assert.Equal(
            AuthRateLimitPolicy.NormalizeAddress(first),
            AuthRateLimitPolicy.NormalizeAddress(second));
        Assert.NotEqual(
            AuthRateLimitPolicy.NormalizeAddress(first),
            AuthRateLimitPolicy.NormalizeAddress(otherSlash64));
    }

    [Fact]
    public void NormalizeAddress_Ipv4MappedIpv6_UsesTheIpv4Form()
    {
        // Kestrel 對 IPv4 連線可能給 `::ffff:a.b.c.d`；不先轉回 IPv4 會與同一來源的
        // 純 IPv4 字串落在不同桶。
        Assert.Equal(
            "203.0.113.40",
            AuthRateLimitPolicy.NormalizeAddress(IPAddress.Parse("::ffff:203.0.113.40")));
    }

    [Fact]
    public void PartitionKey_SameIpv6Slash64_MapsToTheSameBucket()
    {
        var a = new DefaultHttpContext();
        a.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:1:2:aaaa::1");
        var b = new DefaultHttpContext();
        b.Connection.RemoteIpAddress = IPAddress.Parse("2001:db8:1:2:bbbb::2");

        Assert.Equal(
            AuthRateLimitPolicy.PartitionKey(a, 4096),
            AuthRateLimitPolicy.PartitionKey(b, 4096));
    }
}
