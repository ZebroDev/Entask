namespace Entask.Api.Options;

/// <summary>
/// 匿名認證端點的 per-IP 限流設定（section <c>AuthRateLimit</c>）。預設值只在屬性初始化
/// 定義一次——與 <see cref="RateLimitOptions"/> 同一個先例。
///
/// **為什麼是 login／refresh／logout 與 SignalR**：login 驗密碼（PBKDF2，也是憑證填充的
/// 入口），refresh 用 refresh token 換發新的一組，兩者都是匿名且會驗證或簽發憑證的端點。
/// logout 雖然只撤銷呼叫端**已經持有**的 token、不驗密碼也不簽發憑證，但它同樣是匿名端點，
/// 而且每個請求都會對 `RefreshTokens.TokenHash` 做一次等值查詢（索引於同批補上）⇒ 掛一個
/// **寬鬆**的桶（預設 120／分）壓住匿名濫用；它不是猜測防線。SignalR 的 negotiate 每次都會
/// 建立連線協商狀態，掛 per-IP 桶（預設 600／分）壓住重連風暴。
/// ★ **它只涵蓋已認證的請求**：`UseAuthorization()` 排在 `UseRateLimiter()` 之前（`Program.cs`），
/// 而 hub 帶 `[Authorize]` ⇒ 匿名請求在授權層就被 401，**不會**經過這個桶（複閱，2026-12-13）。
/// 這符合它的目的（重連風暴來自已登入的 client）；不要把「匿名探測」當成它的效果。
///
/// **每個端點各自一個桶**：login、refresh、logout、SignalR 的使用頻率與風險不同。共用
/// 一個桶時，一支頻繁刷新 token 的正常前端會先把 login 的名額吃掉；反過來，跨帳號的
/// login 嘗試也會把正常 client 的 refresh 一起鎖掉。分開之後互不影響
/// （<c>LoginAndRefresh_HaveSeparateBuckets</c> 與 <c>LogoutAndLogin_HaveSeparateBuckets</c>
/// 釘住這件事）。
///
/// **數字怎麼來的**：
/// <list type="bullet">
/// <item>login 120：這個桶**不是按單一使用者**抓的——公司出口通常共用一個 IP，
/// 早上同時上班可能幾十到上百人各登入一次；120 的初始額度讓 100 人同時登入也過得去。
/// 真正擋「猜密碼」的是 per-account lockout（失敗 5 次鎖 15 分鐘，<c>Program.cs</c>
/// 的既有機制）——那是**單一帳號**的防線，這一層防的是**跨帳號**的憑證填充，所以它
/// 只需要是「單一主機的洪水上限」，不必是「單一使用者的頻率上限」。</item>
/// <item>refresh 600：正常 client 在 token 到期、多分頁同時載入時會連續換發；公司裡
/// 數百人的 token 同時到期時，請求也會集中在同一個出口 IP。這一桶的價值在「減速」與
/// 「壓住重放風暴」，不是猜測防線——refresh token 是 256-bit 隨機值，猜測不是現實威脅。</item>
/// </list>
///
/// ★ **這些數字是「每個 IP（雜湊桶）」不是「每個人」**：同一個 NAT／CGNAT 出口後面的
/// 使用者共用一份額度。120／600 是按「一間公司共用出口」的規模抓的；更大的出口
/// （數百人以上、多個分公司共用 IP）用 <c>AuthRateLimit:LoginPermitLimit</c>／
/// <c>RefreshPermitLimit</c> 調高——這是執行期設定，不必改程式。分區數
/// （<see cref="PartitionCount"/>）同時是**全域上限**：最壞情況是
/// PartitionCount × 每桶額度——per-IP 限流是**減速器**，不是全站總量保證。
///
/// ★ **「120／600 分」是穩態，不是任何時刻的上界**：token bucket 一開始是滿的
/// （TokenLimit = 120／600），之後每 10 秒補 20／100 個 ⇒ 一個剛開始（或閒置後回來）
/// 的 IP，第一分鐘最多可以送 120 + 120 = 240（login）／600 + 600 = 1200（refresh）
/// 次。要上界就寫「TokenLimit ＋ 窗內補充量」；評估誤傷或容量時不要拿穩態當上界
/// （不變量見 <c>docs/invariants/05-rate-limit-and-config.md</c> 的 L-6）。
///
/// ★ **轉送標頭是這個機制的前提**：生產環境（Fly）的 <c>RemoteIpAddress</c> 是 proxy
/// 位址，客戶端 IP 要由 <c>UseForwardedHeaders</c> 從 <c>Fly-Client-Ip</c> 還原。
/// 若 forwarding 被關掉或設定漂移，**所有客戶端會落在 proxy 那一個桶**（不是 null，
/// 所以不會走 "unknown" 回退）⇒ 全站 login 只剩 120／分。那不是 fail-open，是全域性
/// 停擺；啟動日誌會同時印出 forwarding 模式與生效的 auth 限額，部署時要一起看。
///
/// **窗寬／段數**沿用列舉面限流的切法：60 秒切成 6 個補充週期，避免「整分鐘一到就歸零」
/// 的突刺。推導（<see cref="RateLimitOptions.TokensPerPeriod"/>）與列舉面共用同一份程式，
/// 所以「有效速率不得高於設定速率」那條不變量在這裡自動成立（login 120 ÷ 6 ＝
/// 每 10 秒 20 個 ⇒ 穩態每分鐘 120 個；refresh 600 ÷ 6 ＝ 每 10 秒 100 個 ⇒ 600）。
/// </summary>
public class AuthRateLimitOptions
{
    public const string Section = "AuthRateLimit";

    /// <summary>
    /// <see cref="PartitionCount"/> 的上界。**這一格存在的理由是它本身是記憶體上界**：
    /// 預設 4096；調高它等於調高「最多幾個桶」，不改變「每個桶的額度」。
    /// 沒有上界時，一個營運筆誤（例如 10^8）就能把有界承諾拿掉。
    /// </summary>
    public const int MaxPartitionCount = 65536;

    /// <summary>login 每個分區的初始額度（TokenLimit；穩態速率見類別摘要）。</summary>
    public int LoginPermitLimit { get; set; } = 120;

    /// <summary>refresh 每個分區的初始額度（TokenLimit；穩態速率見類別摘要）。</summary>
    public int RefreshPermitLimit { get; set; } = 600;

    /// <summary>
    /// logout 每個分區的初始額度。**刻意與 login 同級（120）**：logout 的呼叫頻率低於
    /// refresh，但公司共用出口在散場時會集中登出——它只需要是洪水上限，不該反過來誤傷。
    /// </summary>
    public int LogoutPermitLimit { get; set; } = 120;

    /// <summary>
    /// SignalR hub（含 <c>/negotiate</c>）每個分區的初始額度。**600 與 refresh 同級**：
    /// 伺服器重啟後整間公司的 client 會同時重連；桶太小會讓重連風暴自己把恢復拖長。
    /// </summary>
    public int SignalRPermitLimit { get; set; } = 600;

    /// <summary>窗寬（秒），語意同 <see cref="RateLimitOptions.WindowSeconds"/>。</summary>
    public int WindowSeconds { get; set; } = 60;

    /// <summary>窗切成幾個補充週期，語意同 <see cref="RateLimitOptions.SegmentsPerWindow"/>。</summary>
    public int SegmentsPerWindow { get; set; } = 6;

    /// <summary>
    /// 分區（＝IP 雜湊桶）的**數量上限**。這一格是記憶體上界，不是精度旋鈕：
    /// `RateLimitPartition` 的分區快取**沒有淘汰**，所以分區鍵必須是封閉集合
    /// （<see cref="AuthRateLimitPolicy"/> 把 IP 雜湊進固定數量的桶）。
    /// 4096 個桶 × 四個政策（login／refresh／logout／signalr），最壞情況是 16384 個
    /// token bucket 與它們的計時器；
    /// 代價是兩個 IP 可能撞進同一個桶、共用一份**更嚴格**的名額（方向安全）。
    /// 上界見 <see cref="MaxPartitionCount"/>；`Normalized()` 會把過大的值夾住。
    /// </summary>
    public int PartitionCount { get; set; } = 4096;

    /// <summary>
    /// 把非正／過大的值換成可用的設定。**`Program.cs` 在 `AddRateLimiter` 的回呼裡呼叫**
    /// （設定要在 `Build()` 之後才完整，理由見 `Program.cs` 那一則實測）。
    /// 回傳**新物件**、不修改來源：呼叫端若同時持有綁定結果與正規化結果，兩者不會互相汙染。
    /// </summary>
    public AuthRateLimitOptions Normalized()
    {
        var defaults = new AuthRateLimitOptions();
        return new AuthRateLimitOptions
        {
            LoginPermitLimit = LoginPermitLimit < 1 ? defaults.LoginPermitLimit : LoginPermitLimit,
            RefreshPermitLimit = RefreshPermitLimit < 1 ? defaults.RefreshPermitLimit : RefreshPermitLimit,
            LogoutPermitLimit = LogoutPermitLimit < 1 ? defaults.LogoutPermitLimit : LogoutPermitLimit,
            SignalRPermitLimit = SignalRPermitLimit < 1 ? defaults.SignalRPermitLimit : SignalRPermitLimit,
            WindowSeconds = WindowSeconds < 1 ? defaults.WindowSeconds : WindowSeconds,
            SegmentsPerWindow = SegmentsPerWindow < 1 ? defaults.SegmentsPerWindow : SegmentsPerWindow,
            PartitionCount = PartitionCount < 1
                ? defaults.PartitionCount
                : Math.Min(PartitionCount, MaxPartitionCount),
        };
    }

    /// <summary>
    /// login 的限流參數。**每次呼叫都回一個新物件**是刻意的——`Program.cs` 在註冊政策時
    /// 只取一次，之後閉包持有那個實例；這裡不提供可變的共用欄位，避免兩條政策意外共用
    /// 一個實例（那就等於共用一個事實，分開的政策名會說謊）。
    /// </summary>
    public RateLimitOptions LoginLimits() => new()
    {
        PermitLimit = LoginPermitLimit,
        WindowSeconds = WindowSeconds,
        SegmentsPerWindow = SegmentsPerWindow,
    };

    /// <summary>refresh 的限流參數（理由同 <see cref="LoginLimits"/>）。</summary>
    public RateLimitOptions RefreshLimits() => new()
    {
        PermitLimit = RefreshPermitLimit,
        WindowSeconds = WindowSeconds,
        SegmentsPerWindow = SegmentsPerWindow,
    };

    /// <summary>logout 的限流參數（理由同 <see cref="LoginLimits"/>）。</summary>
    public RateLimitOptions LogoutLimits() => new()
    {
        PermitLimit = LogoutPermitLimit,
        WindowSeconds = WindowSeconds,
        SegmentsPerWindow = SegmentsPerWindow,
    };

    /// <summary>SignalR 的限流參數（理由同 <see cref="LoginLimits"/>）。</summary>
    public RateLimitOptions SignalRLimits() => new()
    {
        PermitLimit = SignalRPermitLimit,
        WindowSeconds = WindowSeconds,
        SegmentsPerWindow = SegmentsPerWindow,
    };
}
