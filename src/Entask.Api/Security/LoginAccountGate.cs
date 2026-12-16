namespace Entask.Api.Security;

/// <summary>
/// 登入的 per-account 序列化（1.0.16 審查）。
/// 同一個正規化 username 的登入請求一次只跑一個，覆蓋從 `FindByNameAsync` 到
/// `AccessFailed`／`ResetAccessFailedCount` 與簽發 token 的整段。沒有這層時，
/// 併發的錯誤密碼 burst 會在失敗計數寫回前全部通過 `IsLockedOutAsync`，做出超過 5 次
/// 密碼驗證；實體快照也會互相覆寫。
/// 金鑰是 <c>ILookupNormalizer.NormalizeName</c> 後的 username（大小寫／正規化一致），
/// 並在 `FindByNameAsync` **之前**取得租約 ⇒ 序列化區段內讀到的鎖定狀態與失敗次數都是最新的，
/// 不需要在租約內 Reload 實體。
/// ★ per-process：與 <see cref="PasswordChangeThrottle"/> 同一個 caveat——行程重啟即消失；
///   多實例／多副本各自序列化，最壞情況是「副本數 × 5 次驗證」，不是全域配額。
/// </summary>
public sealed class LoginAccountGate
{
    private readonly KeyedAsyncGate<string> _gates = new();

    public Task<IDisposable> AcquireAsync(string normalizedUsername, CancellationToken cancellationToken = default)
        => _gates.AcquireAsync(normalizedUsername, cancellationToken);
}
