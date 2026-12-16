namespace Entask.Api.Security;

/// <summary>
/// 同一個 key 的序列化租約（per-key，跨 key 互不阻塞）。
/// 參照計數讓沒有等待者／持有者的 key 從字典移除，字典大小上界是「同時有請求在途的 key 數」。
/// 取消權杖只取消「等租約」這一段；已取得租約的呼叫端由回傳的 <see cref="IDisposable"/>
/// 釋放（釋放會歸還參照計數並移除空列）。
/// </summary>
public sealed class KeyedAsyncGate<TKey> where TKey : notnull
{
    private readonly object _lock = new();
    private readonly Dictionary<TKey, Gate> _gates = [];

    public async Task<IDisposable> AcquireAsync(TKey key, CancellationToken cancellationToken = default)
    {
        Gate gate;
        lock (_lock)
        {
            if (!_gates.TryGetValue(key, out gate!))
            {
                gate = new Gate();
                _gates[key] = gate;
            }
            gate.References++;
        }

        try
        {
            await gate.Semaphore.WaitAsync(cancellationToken);
        }
        catch
        {
            ReleaseReference(key, gate, releaseSemaphore: false);
            throw;
        }

        return new GateReleaser(this, key, gate);
    }

    private void ReleaseReference(TKey key, Gate gate, bool releaseSemaphore)
    {
        if (releaseSemaphore) gate.Semaphore.Release();
        lock (_lock)
        {
            gate.References--;
            if (gate.References == 0) _gates.Remove(key);
        }
    }

    private sealed class Gate
    {
        public readonly SemaphoreSlim Semaphore = new(1, 1);
        public int References;
    }

    private sealed class GateReleaser(KeyedAsyncGate<TKey> owner, TKey key, Gate gate) : IDisposable
    {
        private int _released;

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _released, 1) == 0)
                owner.ReleaseReference(key, gate, releaseSemaphore: true);
        }
    }
}
