using Entask.Core;

namespace Entask.Api.Endpoints;

/// <summary>
/// 成員指派端點的通用失敗出口（M2，2026-12-13）。
///
/// 指派端點原本對「使用者不存在」回「使用者不存在」、對「角色無效」回「包含無效的角色」，
/// 兩個訊息**都沒有副作用**就能把「這個帳號存不存在」問出來。合併之後，目標不存在、
/// 目標已停用／刪除、角色清單含無效值三種失敗回**同一個 body**；能區分的只剩「成功」
/// （而成功本身就會改寫成員列、寫稽核，那是功能、不是 oracle）。
///
/// 這裡刻意只留**一個**訊息字面值：三條路徑共用一個出口，才不會某一條哪天被改回去。
/// </summary>
internal static class MemberAssignmentErrors
{
    /// <summary>「目標不存在／已停用／角色無效」共用的 400。</summary>
    public static IResult InvalidTarget() =>
        Results.BadRequest(new { code = ErrorCodes.RequestInvalid, message = "使用者或角色無效" });
}
