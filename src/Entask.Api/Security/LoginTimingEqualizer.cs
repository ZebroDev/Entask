using Entask.Identity.Models;
using Microsoft.AspNetCore.Identity;

namespace Entask.Api.Security;

/// <summary>
/// 讓登入的早退路徑也付一次密碼雜湊成本（舊 M6 同族，2026-12-13）。
///
/// 原本「帳號不存在」「已鎖定」「已停用」三條路徑都在 PBKDF2 **之前** return，
/// 而「密碼錯誤」會做一次雜湊 ⇒ 回應時間可以區分帳號存在性。修法是在這三條路徑的
/// return 前叫用同一個 <see cref="IPasswordHasher{TUser}"/> 驗一個預先產生的 dummy hash；
/// 參數（迭代次數、格式）與真實密碼驗證完全同一份，因為就是同一個 hasher 實例。
///
/// ★ **鎖定／停用也要等成本**：只補「不存在」那一條的話，oracle 只是換形狀
/// ——「不存在」（有雜湊）與「已鎖定」（無雜湊）仍然分得開，而鎖定狀態本身就洩漏帳號存在。
/// ★ dummy hash 在第一次使用時才產生（singleton 的 factory），避免啟動時就多一次 PBKDF2；
/// 它只是一個固定字串的雜湊，不參與任何認證判斷。
/// ★ **IPasswordHasher 在 Identity 是 scoped**，所以這個 singleton 只保存 hash 字串；
/// 每次驗證時由呼叫端帶入當次請求的 hasher（`userManager.PasswordHasher`）——
/// 直接注入 scoped 服務會在建置容器時被 ValidateScopes 擋下（2026-12-13 實測）。
/// </summary>
public sealed class LoginTimingEqualizer(string dummyHash)
{
    public void Equalize(IPasswordHasher<ApplicationUser> hasher, string? password)
        => hasher.VerifyHashedPassword(new ApplicationUser(), dummyHash, password ?? string.Empty);
}
