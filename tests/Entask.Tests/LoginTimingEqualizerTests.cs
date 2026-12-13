using Entask.Api.Security;
using Entask.Identity.Models;

namespace Entask.Tests;

/// <summary>
/// 等化器本身的契約：dummy hash 與真實密碼雜湊用同一個 hasher 參數，且每次呼叫
/// 恰好做一次驗證（含 `password == null`——不可因此多一條提早返回的時序分支）。
/// 端點是否在三個早退路徑呼叫它，由 `LoginTimingTests` 的整合測試釘住。
/// </summary>
public class LoginTimingEqualizerTests
{
    [Fact]
    public void Equalize_PerformsExactlyOneVerification()
    {
        var hasher = new CountingPasswordHasher();
        var equalizer = new LoginTimingEqualizer(
            hasher.HashPassword(new ApplicationUser(), "dummy"));
        hasher.Reset();

        equalizer.Equalize(hasher, "candidate");

        Assert.Equal(1, hasher.VerifyCalls);
    }

    [Fact]
    public void Equalize_NullPassword_StillVerifies()
    {
        var hasher = new CountingPasswordHasher();
        var equalizer = new LoginTimingEqualizer(
            hasher.HashPassword(new ApplicationUser(), "dummy"));
        hasher.Reset();

        equalizer.Equalize(hasher, null);

        Assert.Equal(1, hasher.VerifyCalls);
    }
}
