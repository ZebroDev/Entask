using Entask.Core.Entities;

namespace Entask.Infrastructure.Data;

/// <summary>
/// 專案成員列的有效性述詞（N17，2026-12-13；1.0.15 審查 Low 補讀取面）。
///
/// 合法列的角色是系統範本（<c>Role.TeamId == null</c>）或**專案所屬團隊**的自訂角色。
/// 跨團隊自訂角色列在 `PermissionChecker` 已不貢獻權限，但「是不是專案成員」的讀取面
/// （專案清單可見性、卡片成員／審查者指派、同隊複製）若不過濾，仍會把既有列當成成員。
/// 補上這層縱深防禦；既有列的**一次性清理**由 migration
/// `20261215105026_RemoveCrossTeamProjectMemberRows` 負責。
/// </summary>
public static class ProjectMemberQueryExtensions
{
    public static IQueryable<ProjectMember> EffectiveOnly(this IQueryable<ProjectMember> query)
        => query.Where(m => m.Role.TeamId == null || m.Role.TeamId == m.Project.TeamId);
}
