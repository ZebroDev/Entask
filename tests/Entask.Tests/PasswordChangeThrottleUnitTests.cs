using Entask.Api.Security;

namespace Entask.Tests;

/// <summary>
/// N19 的視窗語意。端點整合測試用真實時鐘，只驗「5 次後擋下、成功歸零、per-user 隔離」；
/// 15 分鐘的邊界必須用可控時鐘才驗得準，也才不會讓測試等 15 分鐘。
/// </summary>
public class PasswordChangeThrottleUnitTests
{
    private sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    private static readonly DateTimeOffset Start = new(2026, 12, 13, 12, 0, 0, TimeSpan.Zero);

    private static (PasswordChangeThrottle Throttle, FakeTimeProvider Time) Create()
    {
        var time = new FakeTimeProvider(Start);
        return (new PasswordChangeThrottle(time), time);
    }

    [Fact]
    public void FourFailures_DoNotBlock_FifthBlocks()
    {
        var (throttle, _) = Create();
        var user = Guid.NewGuid();

        for (var i = 0; i < 4; i++) throttle.RecordFailure(user);

        Assert.False(throttle.IsBlocked(user, out var retryAfter));
        Assert.Equal(0, retryAfter);

        throttle.RecordFailure(user);

        Assert.True(throttle.IsBlocked(user, out retryAfter));
        Assert.InRange(retryAfter, 1, (int)PasswordChangeThrottle.Window.TotalSeconds);
    }

    [Fact]
    public void WindowExpiry_UnblocksAndStartsFresh()
    {
        var (throttle, time) = Create();
        var user = Guid.NewGuid();
        for (var i = 0; i < PasswordChangeThrottle.MaxFailures; i++) throttle.RecordFailure(user);
        Assert.True(throttle.IsBlocked(user, out _));

        time.Now = Start + PasswordChangeThrottle.Window;

        Assert.False(throttle.IsBlocked(user, out _));

        // 過期後的第一次失敗是新的一窗，不是延續舊的 5 次。
        throttle.RecordFailure(user);
        Assert.False(throttle.IsBlocked(user, out _));
    }

    [Fact]
    public void FailureJustBeforeExpiry_StartsNewWindow()
    {
        var (throttle, time) = Create();
        var user = Guid.NewGuid();

        throttle.RecordFailure(user);
        time.Now = Start + PasswordChangeThrottle.Window - TimeSpan.FromSeconds(1);
        for (var i = 1; i < PasswordChangeThrottle.MaxFailures; i++) throttle.RecordFailure(user);
        Assert.True(throttle.IsBlocked(user, out _));

        // 從第一筆起算滿 15 分鐘 ⇒ 舊窗失效；不是從最後一筆起算。
        time.Now = Start + PasswordChangeThrottle.Window;
        Assert.False(throttle.IsBlocked(user, out _));
    }

    [Fact]
    public void Reset_UnblocksImmediately()
    {
        var (throttle, _) = Create();
        var user = Guid.NewGuid();
        for (var i = 0; i < PasswordChangeThrottle.MaxFailures; i++) throttle.RecordFailure(user);
        Assert.True(throttle.IsBlocked(user, out _));

        throttle.Reset(user);

        Assert.False(throttle.IsBlocked(user, out _));
    }

    [Fact]
    public void FailuresArePerUser()
    {
        var (throttle, _) = Create();
        var blocked = Guid.NewGuid();
        var other = Guid.NewGuid();

        for (var i = 0; i < PasswordChangeThrottle.MaxFailures; i++) throttle.RecordFailure(blocked);

        Assert.True(throttle.IsBlocked(blocked, out _));
        Assert.False(throttle.IsBlocked(other, out _));
    }

    [Fact]
    public async Task AcquireAsync_AlreadyCanceledToken_ThrowsAndReleasesReference()
    {
        var (throttle, _) = Create();
        var user = Guid.NewGuid();
        using var cts = new CancellationTokenSource();
        cts.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => throttle.AcquireAsync(user, cts.Token));

        // 取消沒有把參照計數留在字典裡：之後仍可正常取得租約。
        using var lease = await throttle.AcquireAsync(user).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(lease);
    }

    [Fact]
    public async Task AcquireAsync_CanceledWhileWaiting_ThrowsAndReleasesReference()
    {
        var (throttle, _) = Create();
        var user = Guid.NewGuid();
        var held = await throttle.AcquireAsync(user);
        try
        {
            using var cts = new CancellationTokenSource();
            var waiting = throttle.AcquireAsync(user, cts.Token);
            cts.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => waiting);
        }
        finally
        {
            held.Dispose();
        }

        using var next = await throttle.AcquireAsync(user).WaitAsync(TimeSpan.FromSeconds(5));
        Assert.NotNull(next);
    }
}
