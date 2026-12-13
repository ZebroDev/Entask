using System.Security.Claims;
using Entask.Api.Endpoints;
using Entask.Core.Abstractions;
using Entask.Identity;
using Entask.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;

namespace Entask.Api.Authorization;

/// <summary>
/// N16（2026-12-13）：授予或編輯後的權限集合必須是**授予者**有效權限的子集。
///
/// 三個入口共用這條規則：團隊成員指派、團隊角色建立／編輯、專案成員指派。
/// 沒有它時，只帶 `team.member.manage` 的自訂角色可以把「團隊經理」模板指派給自己
/// （或改自己持有的角色加滿權限），直接穿過委派邊界。
///
/// 判準是**權限碼集合**，不是角色 ID：同一個權限可以來自系統範本、團隊自訂角色或
/// 專案角色；角色 ID 的包含關係分不出「授予後會不會多出新權限」。
///
/// **admin 豁免**：與 `RequirePermission` 的 admin 放行同一個判準（token 裡的
/// <see cref="AdminClaim"/>）——admin 本來就有全部權限，子集檢查對它恆真，但顯式
/// 放行讓「豁免」是寫出來的、不是靠 `PermissionChecker` 的實作細節。
/// </summary>
internal static class RoleGrantGuard
{
    /// <summary>團隊成員指派：被授予角色的權限聯集 ⊆ 操作者在該團隊的有效權限。</summary>
    public static async Task<bool> CanGrantTeamRolesAsync(
        EntaskDbContext db, IPermissionChecker permissions, ClaimsPrincipal principal,
        Guid teamId, IReadOnlyCollection<Guid> roleIds)
    {
        if (IsAdmin(principal)) return true;
        var codes = await PermissionCodesOfRolesAsync(db, roleIds);
        return await IsSubsetOfTeamAsync(permissions, principal, teamId, codes);
    }

    /// <summary>團隊角色建立／編輯：送出的權限碼必須⊆ 操作者在該團隊的有效權限。</summary>
    public static async Task<bool> CanGrantTeamPermissionCodesAsync(
        IPermissionChecker permissions, ClaimsPrincipal principal,
        Guid teamId, IReadOnlyCollection<string> permissionCodes)
    {
        if (IsAdmin(principal)) return true;
        return await IsSubsetOfTeamAsync(permissions, principal, teamId, permissionCodes);
    }

    /// <summary>專案成員指派：被授予角色的權限聯集 ⊆ 操作者在該專案的有效權限。</summary>
    public static async Task<bool> CanGrantProjectRolesAsync(
        EntaskDbContext db, IPermissionChecker permissions, ClaimsPrincipal principal,
        Guid projectId, IReadOnlyCollection<Guid> roleIds)
    {
        if (IsAdmin(principal)) return true;
        var codes = await PermissionCodesOfRolesAsync(db, roleIds);
        if (codes.Count == 0) return true;
        var effective = await permissions.GetProjectEffectivePermissionsAsync(
            BoardEndpoints.CurrentUserId(principal), projectId);
        return codes.All(effective.Contains);
    }

    private static async Task<bool> IsSubsetOfTeamAsync(
        IPermissionChecker permissions, ClaimsPrincipal principal, Guid teamId,
        IReadOnlyCollection<string> permissionCodes)
    {
        if (permissionCodes.Count == 0) return true;
        var effective = await permissions.GetEffectivePermissionsAsync(
            BoardEndpoints.CurrentUserId(principal), teamId);
        return permissionCodes.All(effective.Contains);
    }

    private static async Task<List<string>> PermissionCodesOfRolesAsync(
        EntaskDbContext db, IReadOnlyCollection<Guid> roleIds)
    {
        var ids = roleIds.ToList();
        if (ids.Count == 0) return [];
        return await db.Roles
            .Where(r => ids.Contains(r.Id))
            .SelectMany(r => r.RolePermissions)
            .Select(rp => rp.Permission.Code)
            .Distinct()
            .ToListAsync();
    }

    private static bool IsAdmin(ClaimsPrincipal principal)
        => principal.FindFirstValue(AdminClaim.Type) == AdminClaim.Value;
}
