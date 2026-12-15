namespace Entask.Api.Security;

/// <summary>
/// `PUT /api/me/password` 的**失敗**限流（外部安全審查 N19，2026-12-13）。
///
/// 動機：拿到 access token 的人可以無限猜「現行密碼」——那條路徑不經過登入，
/// 所以 Identity 的 per-account lockout 罩不到它。裁定的形狀是
/// **5 次失敗／15 分鐘、per-user、429、成功歸零、不鎖帳號**：
/// <list type="bullet">
/// <item>只計 Identity 的 <c>PasswordMismatch</c>。新密碼不合規則之類的失敗不消耗額度
/// ——它們不是猜測現行密碼的訊號。</item>
/// <item>**不呼叫 <c>AccessFailedAsync</c>**：那會讓打錯現行密碼變成鎖帳號，與「不鎖帳號」
/// 的裁定相反，而且 token 已遺失的人可以把帳號鎖死。</item>
/// <item>窗是**固定窗**（從第一次失敗起算），成功一次就清掉。沒有滑動窗的必要：
/// 5 次／15 分鐘的額度很小，固定窗的邊界突刺不構成威脅。</item>
/// </list>
///
/// ★ **per-process**：計數只在記憶體裡，與既有的列舉面限流同一個 caveat——行程重啟即
///   歸零；多實例／多副本各自計數，最壞情況是「副本數 × 5 次驗證」。這是行程內的減速器，
///   不是全域配額；需要跨行程共用時得換成共用儲存（另一個決定）。
/// ★ **併發**：`AcquireAsync` 讓同一使用者的「檢查額度 → 驗證 → 記失敗」序列化；
///   併發請求排隊後看到的是更新過的計數 ⇒ 同一窗內不會突刺超過 <see cref="MaxFailures"/>
///   次現行密碼失敗驗證（1.0.15 審查 Low：原本先檢查再 await 驗證，所有併發請求都能在計數更新前通過）。
/// ★ **金鑰是 userId**，字典的大小上界就是使用者數（不像 IP 分區那樣需要固定桶數）；
///   過期列只在下一次同使用者請求時清掉，不會無限成長。
/// </summary>
public sealed class PasswordChangeThrottle
{
    public const int MaxFailures = 5;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly TimeProvider _time;
    private readonly object _gate = new();
    private readonly Dictionary<Guid, Entry> _entries = [];
    private readonly object _gatesLock = new();
    private readonly Dictionary<Guid, Gate> _gates = [];

    public PasswordChangeThrottle(TimeProvider time) => _time = time;

    /// <summary>
    /// 取得同一個使用者的驗證序列化租約（per-user，跨使用者互不阻塞）。
    /// 回傳的 <see cref="IDisposable"/> 在釋放時交還；呼叫端必須在 `using` 內做完
    /// `IsBlocked` → `ChangePasswordAsync` → `RecordFailure`／`Reset` 整段。
    /// </summary>
    public async Task<IDisposable> AcquireAsync(Guid userId)
    {
        Gate gate;
        lock (_gatesLock)
        {
            if (!_gates.TryGetValue(userId, out gate!))
            {
                gate = new Gate();
                _gates[userId] = gate;
            }
            gate.References++;
        }

        try
        {
            await gate.Semaphore.WaitAsync();
        }
        catch
        {
            ReleaseReference(userId, gate, releaseSemaphore: false);
            throw;
        }

        return new GateReleaser(this, userId, gate);
    }

    private void ReleaseReference(Guid userId, Gate gate, bool releaseSemaphore)
    {
        if (releaseSemaphore) gate.Semaphore.Release();
        lock (_gatesLock)
        {
            gate.References--;
            if (gate.References == 0) _gates.Remove(userId);
        }
    }

    /// <summary>
    /// 這個使用者現在是否已被擋下。第二個參數是 `Retry-After` 的秒數（未擋下時為 0）。
    /// 窗已過期時順手移除該列，下一次失敗會從 1 重新起算。
    /// </summary>
    public bool IsBlocked(Guid userId, out int retryAfterSeconds)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(userId, out var entry))
            {
                retryAfterSeconds = 0;
                return false;
            }

            var elapsed = _time.GetUtcNow() - entry.WindowStart;
            if (elapsed >= Window)
            {
                _entries.Remove(userId);
                retryAfterSeconds = 0;
                return false;
            }

            if (entry.Failures < MaxFailures)
            {
                retryAfterSeconds = 0;
                return false;
            }

            retryAfterSeconds = (int)Math.Ceiling((Window - elapsed).TotalSeconds);
            return true;
        }
    }

    /// <summary>記一次「現行密碼錯誤」。窗已過期時視為新的一窗。</summary>
    public void RecordFailure(Guid userId)
    {
        lock (_gate)
        {
            var now = _time.GetUtcNow();
            if (!_entries.TryGetValue(userId, out var entry) || now - entry.WindowStart >= Window)
                _entries[userId] = new Entry(1, now);
            else
                _entries[userId] = entry with { Failures = entry.Failures + 1 };
        }
    }

    /// <summary>成功改密碼後歸零。</summary>
    public void Reset(Guid userId)
    {
        lock (_gate) _entries.Remove(userId);
    }

    private readonly record struct Entry(int Failures, DateTimeOffset WindowStart);

    private sealed class Gate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int References;
    }

    private sealed class GateReleaser(PasswordChangeThrottle owner, Guid userId, Gate gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ReleaseReference(userId, gate, releaseSemaphore: true);
        }
    }
}
