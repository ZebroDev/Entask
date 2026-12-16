using Entask.Core.Entities;

namespace Entask.Infrastructure.Data;

/// <summary>
/// 團隊成員列的有效性述詞（1.0.16 審查）。
///
/// 合法列的角色是系統範本（<c>Role.TeamId == null</c>）或**成員所屬團隊**的自訂角色。
/// 跨團隊自訂角色列不貢獻團隊權限聯集、專案有效權限的團隊聯集，也不讓專案出現在可見性述詞。
/// 新增讀取團隊角色權限／可見性的站點必須帶這個述詞。
/// </summary>
public static class TeamMemberQueryExtensions
{
    public static IQueryable<TeamMember> EffectiveRoleOnly(this IQueryable<TeamMember> query)
        => query.Where(m => m.Role.TeamId == null || m.Role.TeamId == m.TeamId);
}
