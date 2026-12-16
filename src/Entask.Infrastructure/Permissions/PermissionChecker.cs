using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Entask.Core;
using Entask.Core.Abstractions;
using Entask.Identity;
using Entask.Infrastructure.Data;

namespace Entask.Infrastructure.Permissions;

public class PermissionChecker : IPermissionChecker
{
    private readonly EntaskDbContext _db;
    private readonly IMemoryCache _cache;
    private readonly PermissionCacheVersion _version;

    public PermissionChecker(EntaskDbContext db, IMemoryCache cache, PermissionCacheVersion version)
    {
        _db = db;
        _cache = cache;
        _version = version;
    }

    public async Task<HashSet<string>> GetEffectivePermissionsAsync(Guid userId, Guid teamId)
    {
        var isAdmin = await _db.UserClaims.AnyAsync(c =>
            c.UserId == userId && c.ClaimType == AdminClaim.Type && c.ClaimValue == AdminClaim.Value);
        if (isAdmin) return AllPermissionCodes();

        // 世代號在鍵裡：角色／成員異動會 Bump，舊世代的鍵立刻不再被讀取。
        var cacheKey = $"perm:v{_version.Value}:{userId}:{teamId}";
        if (_cache.TryGetValue<HashSet<string>>(cacheKey, out var cached)) return cached!;

        // 團隊角色聯集（1.0.16 審查縱深防禦）：只採計系統範本或**成員所屬團隊**的自訂角色。
        var codes = await _db.TeamMembers
            .Where(m => m.UserId == userId && m.TeamId == teamId)
            .EffectiveRoleOnly()
            .SelectMany(m => m.Role.RolePermissions)
            .Select(rp => rp.Permission.Code)
            .Distinct()
            .ToListAsync();

        var set = new HashSet<string>(codes);
        _cache.Set(cacheKey, set, TimeSpan.FromSeconds(30));
        return set;
    }

    public async Task<bool> HasPermissionAsync(Guid userId, Guid teamId, string permissionCode) =>
        (await GetEffectivePermissionsAsync(userId, teamId)).Contains(permissionCode);

    public async Task<HashSet<string>> GetProjectEffectivePermissionsAsync(Guid userId, Guid projectId)
    {
        var isAdmin = await _db.UserClaims.AnyAsync(c =>
            c.UserId == userId && c.ClaimType == AdminClaim.Type && c.ClaimValue == AdminClaim.Value);
        if (isAdmin) return AllPermissionCodes();

        var cacheKey = $"perm:p:v{_version.Value}:{projectId}:{userId}";
        if (_cache.TryGetValue<HashSet<string>>(cacheKey, out var cached)) return cached!;

        var project = await _db.Projects
            .Where(p => p.Id == projectId)
            .Select(p => new { p.TeamId })
            .FirstOrDefaultAsync();
        if (project is null) return [];

        // 專案角色聯集（N17 縱深防禦，2026-12-13）：只採計系統範本或**專案團隊**的自訂角色。
        // 跨團隊列即使存在（N15 複製或修法前的資料）也不生效——他隊的 role.manage
        // 不能改到本專案的權限。端點側的 RoleIdsValidAsync 擋新列，這裡擋既有的。
        var projectCodes = await _db.ProjectMembers
            .Where(m => m.ProjectId == projectId && m.UserId == userId
                && (m.Role.TeamId == null || m.Role.TeamId == project.TeamId))
            .SelectMany(m => m.Role.RolePermissions)
            .Select(rp => rp.Permission.Code)
            .Distinct()
            .ToListAsync();

        // 所屬團隊角色聯集（僅當使用者是該團隊成員；只採計系統範本或該團隊的自訂角色）
        var teamCodes = await _db.TeamMembers
            .Where(m => m.UserId == userId && m.TeamId == project.TeamId)
            .EffectiveRoleOnly()
            .SelectMany(m => m.Role.RolePermissions)
            .Select(rp => rp.Permission.Code)
            .Distinct()
            .ToListAsync();

        var set = new HashSet<string>(projectCodes.Concat(teamCodes));
        _cache.Set(cacheKey, set, TimeSpan.FromSeconds(30));
        return set;
    }

    public async Task<bool> HasProjectPermissionAsync(Guid userId, Guid projectId, string permissionCode) =>
        (await GetProjectEffectivePermissionsAsync(userId, projectId)).Contains(permissionCode);

    private static HashSet<string> AllPermissionCodes() => new(PermissionCodes.All);
}
