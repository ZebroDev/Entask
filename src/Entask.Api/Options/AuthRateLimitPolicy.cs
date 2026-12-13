using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.RateLimiting;

namespace Entask.Api.Options;

/// <summary>
/// 匿名認證端點（login／refresh／logout）與 SignalR hub 的 per-IP 限流政策。政策名、
/// 分區鍵、限流器形狀都在這裡
/// ——與 <see cref="RateLimitPolicy"/> 同一個理由：名字被多處引用，字面值寫成多份時
/// 打錯字只會在請求路徑上變成 500（「No policy with name '…' was found」）。
///
/// ★ **分區鍵是「IP 雜湊到固定數量的桶」，不是 IP 本身**：ASP.NET Core 的
/// `RateLimitPartition` 快取**只進不出**（沒有淘汰，見 <see cref="RateLimitPolicy.CreateLimiter"/>
/// 的警告）。列舉面限流可以安全地用 user id，因為那是已認證使用者的封閉集合；IP 是開放鍵
/// ⇒ 直接用 IP 當鍵就是無界記憶體（每個來源各一個桶與計時器）。這裡把 IP 用 FNV-1a
/// 雜湊進 <see cref="AuthRateLimitOptions.PartitionCount"/> 個桶，記憶體因此有上界；
/// 代價是兩個 IP 可能撞桶、共用更嚴格的名額——方向是安全的。
///
/// ★ **IPv6 先聚合到 /64**（<see cref="NormalizeAddress"/>）：一般訂閱者握有一整個 /64，
/// 隱私位址會在同一個 /64 內輪換。若拿完整位址當雜湊輸入，攻擊者用一個 /64 變換介面
/// 識別碼就能覆蓋全部 4096 個桶，把 per-IP 防線放大成 4096 倍。IPv4 不做 /24 聚合：
/// NAT 已經把大量使用者放在同一個位址，再聚合只會擴大誤傷。
///
/// ★ **它依賴轉送標頭中介層先跑**：生產環境（Fly）的 `Connection.RemoteIpAddress`
/// 是 proxy 位址，真正客戶端在 `Fly-Client-Ip`；`Program.cs` 的 `UseForwardedHeaders`
/// 排在限流器**之前**（2026-10-12 的 hardening），所以這裡讀到的是客戶端 IP。
/// 只有 `RemoteIpAddress` **為 null** 時才回退 <see cref="UnknownBucket"/>（TestServer
/// 的預設 peer；一般本機請求會是 127.0.0.1／::1，走自己的桶）。**forwarding 設定失效
/// 不會走到這個回退**——它會讓所有客戶端共用 proxy 的位址，也就是共用一個桶
/// （見 `AuthRateLimitOptions` 類別摘要的部署警告）。
/// **已知殘餘風險**：同組織 6PN 直連可以偽造 `Fly-*` 標頭，因此可以選擇落在哪個桶；
/// 它換不到無限名額（桶數固定、每個桶仍有上限），只是能把別人的桶排空。
/// </summary>
public static class AuthRateLimitPolicy
{
    /// <summary>login 的政策名（<c>Program.cs</c> 註冊、<c>AuthEndpoints</c> 掛載）。</summary>
    public const string LoginName = "auth-login";

    /// <summary>refresh 的政策名。</summary>
    public const string RefreshName = "auth-refresh";

    /// <summary>logout 的政策名（寬鬆桶；見 <see cref="AuthRateLimitOptions"/>）。</summary>
    public const string LogoutName = "auth-logout";

    /// <summary>SignalR hub（含 negotiate）的政策名。</summary>
    public const string SignalRName = "signalr";

    /// <summary>取不到 <c>RemoteIpAddress</c> 時的分區來源字串。</summary>
    private const string UnknownBucket = "unknown";

    // FNV-1a 32 位元。選它是因為**跨行程穩定**：string.GetHashCode 在 .NET 是
    // 每個行程隨機化的，同一個 IP 在重啟後會換桶；FNV 讓分區行為可重現、也讓
    // `AuthRateLimitOptionsTests` 能釘住具體的桶號。
    private const uint FnvOffsetBasis = 2166136261;
    private const uint FnvPrime = 16777619;

    /// <summary>
    /// 把位址正規化成**分區的粒度**：IPv4-mapped IPv6 轉回 IPv4；IPv6 只留前 64 位元
    /// （把介面識別碼歸零）；IPv4 原樣。**這是安全性質，不是排版**：見類別摘要的 /64 說明。
    /// </summary>
    public static string NormalizeAddress(IPAddress address)
    {
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }
        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return address.ToString();
        }
        var bytes = address.GetAddressBytes();
        Array.Clear(bytes, 8, 8);
        return new IPAddress(bytes).ToString();
    }

    /// <summary>
    /// IP → 桶號。`partitionCount` 非正時回 <c>0</c>（全部共用一個桶）：那是**更嚴格**的
    /// 退化，不是放行；請求路徑上的東西不該因為一個尚未正規化的設定而拋。
    /// **`Program.cs` 會先把非正的值換成預設值**，這個防禦是給「下一個人直接呼叫」的情境。
    /// </summary>
    public static int ShardIndex(string ipAddress, int partitionCount)
    {
        var count = Math.Max(1, partitionCount);
        var hash = FnvOffsetBasis;
        foreach (var b in Encoding.UTF8.GetBytes(ipAddress))
        {
            hash ^= b;
            hash *= FnvPrime;
        }
        return (int)(hash % (uint)count);
    }

    /// <summary>
    /// 這個請求所屬的桶。**不回 null、不拋例外**：它在每個受保護請求的路徑上跑，
    /// 失敗會變成 500（限流器把服務打掛）或「每請求一個新桶」（限流的反面）。
    /// </summary>
    public static int PartitionKey(HttpContext context, int partitionCount) =>
        ShardIndex(
            context.Connection.RemoteIpAddress is { } address
                ? NormalizeAddress(address)
                : UnknownBucket,
            partitionCount);

    /// <summary>
    /// 建立這個請求所屬分區的限流器。**用 token bucket**，理由與列舉面限流相同：
    /// `OnRejected` 要從租約讀 <c>MetadataName.RetryAfter</c> 送 `Retry-After`，
    /// 而滑動窗的租約永遠不帶它（實測）。選項形狀由
    /// <see cref="RateLimitOptions.ToTokenBucketOptions"/> 提供（兩條政策共用），
    /// 這裡不寫任何限額。
    /// </summary>
    public static RateLimitPartition<int> CreateLimiter(
        HttpContext context,
        RateLimitOptions limits,
        int partitionCount) =>
        RateLimitPartition.GetTokenBucketLimiter(
            PartitionKey(context, partitionCount),
            _ => limits.ToTokenBucketOptions());
}
