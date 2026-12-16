using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.EntityFrameworkCore.Migrations.Operations;
using Microsoft.Extensions.DependencyInjection;
using Entask.Core;
using Entask.Core.Entities;
using Entask.Infrastructure.Data;
using Entask.Infrastructure.Migrations;

namespace Entask.Tests;

/// <summary>
/// 1.0.16 審查：1.0.15 的 `RemoveCrossTeamProjectMemberRows` 只刪了跨團隊
/// `ProjectMembers` 列，卻沒有處理「僅靠那些列成立的既有 CardMembers／CardReviews 指派」。
/// 修法：新 migration `RemoveOrphanCardAssignments` 一次性清理——
/// <list type="bullet">
/// <item>`CardMembers` 硬刪：使用者對該專案沒有有效 ProjectMember 列、沒有專案團隊中
/// 具 project./board./card. 權限的有效 TeamMember 列、也不是 admin。</item>
/// <item>`CardReviews` 軟刪（設 RemovedAt）：只限現任 Pending 列（RemovedAt IS NULL），
/// Approved／Rejected 與已軟刪列保留（FPY 歷史與分母）。</item>
/// </list>
/// 這裡直接寫入列模擬修法前的資料，逐類釘住保留與刪除兩側。
/// ★ 同一個 factory 的後續測試共用同一顆 DB ⇒ 使用者名稱帶唯一字尾。
/// </summary>
[Collection("ApiTests")]
public class OrphanAssignmentCleanupTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "oac_" + Guid.NewGuid().ToString("N")[..8];
    private const string Password = "Password1!";
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public OrphanAssignmentCleanupTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    private async Task<string> AdminTokenAsync()
        => await TestAuth.GetAdminTokenAsync(_factory, _client);

    private static async Task AssertOkAsync(HttpResponseMessage resp)
    {
        if (resp.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"expected 200, got {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
    }

    private async Task<string> CreateTeamAsync(string adminToken, string name)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/teams")
        {
            Content = JsonContent.Create(new { name }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task<Guid> CreateUserAsync(string adminToken, string username, bool isAdmin = false)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/users")
        {
            Content = JsonContent.Create(new { username, password = Password, displayName = username, isAdmin }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return Guid.Parse((await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("userId").GetString()!);
    }

    private async Task<string> CreateRoleAsync(string adminToken, string teamId, params string[] permissionCodes)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/teams/{teamId}/roles")
        {
            Content = JsonContent.Create(new { name = $"{Prefix}-role-{Guid.NewGuid():N}", description = (string?)null, permissionCodes }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task AssignTeamMemberAsync(string adminToken, string teamId, string username, params string[] roleIds)
    {
        using var req = new HttpRequestMessage(HttpMethod.Put, $"/api/teams/{teamId}/members")
        {
            Content = JsonContent.Create(new { username, roleIds }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
    }

    private async Task<string> CreateProjectAsync(string adminToken, string teamId, string name)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/projects")
        {
            Content = JsonContent.Create(new { name, description = (string?)null }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        req.Headers.Add("X-Team-Id", teamId);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task AddProjectMemberAsync(string adminToken, string projectId, Guid userId, string roleId)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{projectId}/members")
        {
            Content = JsonContent.Create(new { userId, roleIds = new[] { roleId } }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
    }

    private async Task<Guid> CreateCardAsync(string adminToken, string projectId, string title)
    {
        async Task<string> PostAsync(string url, object body)
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, url)
            {
                Content = JsonContent.Create(body),
            };
            req.Headers.Authorization = new("Bearer", adminToken);
            using var resp = await _client.SendAsync(req);
            await AssertOkAsync(resp);
            return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        }

        var boardId = await PostAsync($"/api/projects/{projectId}/boards", new { name = "看板" });
        var listId = await PostAsync($"/api/boards/{boardId}/lists", new { name = "列表" });
        return Guid.Parse(await PostAsync($"/api/lists/{listId}/cards", new { title }));
    }

    private async Task SeedProjectMemberRowAsync(string projectId, Guid userId, string roleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = Guid.Parse(projectId),
            UserId = userId,
            RoleId = Guid.Parse(roleId),
            JoinedAt = DateTime.UtcNow,
            JoinedLocalDate = DateOnly.FromDateTime(DateTime.UtcNow),
        });
        await db.SaveChangesAsync();
    }

    private async Task SeedTeamMemberRowAsync(string teamId, Guid userId, string roleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.TeamMembers.Add(new TeamMember
        {
            Id = Guid.NewGuid(),
            TeamId = Guid.Parse(teamId),
            UserId = userId,
            RoleId = Guid.Parse(roleId),
            JoinedAt = DateTime.UtcNow,
            JoinedLocalDate = DateOnly.FromDateTime(DateTime.UtcNow),
        });
        await db.SaveChangesAsync();
    }

    private async Task AddLegacyAdminClaimAsync(Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.UserClaims.Add(new IdentityUserClaim<Guid>
        {
            UserId = userId,
            ClaimType = "taskify:admin",
            ClaimValue = "true",
        });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> FirstSystemRoleIdAsync()
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EntaskDbContext>()
            .Roles.Where(r => r.TeamId == null).Select(r => r.Id).FirstAsync();
    }

    private async Task SeedCardAssignmentAsync(Guid cardId, Guid userId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.CardMembers.Add(new CardMember { CardId = cardId, UserId = userId });
        await db.SaveChangesAsync();
    }

    private async Task<Guid> SeedReviewAsync(Guid cardId, Guid userId, string status, DateTime? removedAt = null)
    {
        var id = Guid.NewGuid();
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.CardReviews.Add(new CardReview
        {
            Id = id,
            CardId = cardId,
            ReviewerUserId = userId,
            Status = status,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
            RemovedAt = removedAt,
        });
        await db.SaveChangesAsync();
        return id;
    }

    private sealed class ExposedCleanupMigration : RemoveOrphanCardAssignments
    {
        public void RunUp(MigrationBuilder builder) => Up(builder);
    }

    [Fact]
    public async Task CleanupMigration_RemovesOnlyOrphanAssignments_AndSoftDeletesOnlyPendingReviews()
    {
        var adminToken = await AdminTokenAsync();
        var teamA = await CreateTeamAsync(adminToken, $"{Prefix}-A");
        var teamB = await CreateTeamAsync(adminToken, $"{Prefix}-B");
        var roleA = await CreateRoleAsync(adminToken, teamA, PermissionCodes.ProjectRead);
        var roleB = await CreateRoleAsync(adminToken, teamB, PermissionCodes.ProjectRead);
        var projectA = await CreateProjectAsync(adminToken, teamA, $"{Prefix}-專案");
        var card1 = await CreateCardAsync(adminToken, projectA, $"{Prefix}-卡片1");
        var card2 = await CreateCardAsync(adminToken, projectA, $"{Prefix}-卡片2");

        // 1. orphan：B 隊成員 + 直接寫入的跨團隊專案角色列（1.0.15 migration 會刪掉的列）。
        var orphanName = $"{Prefix}_orphan";
        var orphanId = await CreateUserAsync(adminToken, orphanName);
        await AssignTeamMemberAsync(adminToken, teamB, orphanName, roleB);
        await SeedProjectMemberRowAsync(projectA, orphanId, roleB);
        await SeedCardAssignmentAsync(card1, orphanId);
        var orphanPendingReviewId = await SeedReviewAsync(card1, orphanId, ReviewStatuses.Pending);
        var oldRemovedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc);
        var orphanAlreadyRemovedReviewId = await SeedReviewAsync(
            card1, orphanId, ReviewStatuses.Pending, removedAt: oldRemovedAt);
        var orphanApprovedReviewId = await SeedReviewAsync(card2, orphanId, ReviewStatuses.Approved);
        var orphanRejectedReviewId = await SeedReviewAsync(card2, orphanId, ReviewStatuses.Rejected);

        // 2. validMember：有效的專案成員列（專案團隊的自訂角色）⇒ 保留。
        var validName = $"{Prefix}_valid";
        var validId = await CreateUserAsync(adminToken, validName);
        await AssignTeamMemberAsync(adminToken, teamA, validName, roleA);
        await AddProjectMemberAsync(adminToken, projectA, validId, roleA);
        await SeedCardAssignmentAsync(card1, validId);
        var validPendingReviewId = await SeedReviewAsync(card1, validId, ReviewStatuses.Pending);

        // 3. teamPerm：沒有專案成員列，但有專案團隊中具 project. 權限的有效團隊角色 ⇒ 保留。
        var teamPermName = $"{Prefix}_teamperm";
        var teamPermId = await CreateUserAsync(adminToken, teamPermName);
        await AssignTeamMemberAsync(adminToken, teamA, teamPermName, roleA);
        await SeedCardAssignmentAsync(card1, teamPermId);
        var teamPermPendingReviewId = await SeedReviewAsync(card1, teamPermId, ReviewStatuses.Pending);

        // 4. admin：沒有專案成員列也不是團隊成員，但有 admin claim ⇒ 保留。
        var adminName = $"{Prefix}_admin2";
        var adminId = await CreateUserAsync(adminToken, adminName, isAdmin: true);
        await SeedCardAssignmentAsync(card1, adminId);
        var adminPendingReviewId = await SeedReviewAsync(card1, adminId, ReviewStatuses.Pending);

        // 5. crossTeamTeamMember：TeamMember 列在 A 隊，但指向 B 隊的自訂角色
        //    （無效團隊角色列）⇒ 不算團隊權限 ⇒ 視為孤兒清理。
        var crossTeamName = $"{Prefix}_crossteam";
        var crossTeamId = await CreateUserAsync(adminToken, crossTeamName);
        await SeedTeamMemberRowAsync(teamA, crossTeamId, roleB);
        await SeedCardAssignmentAsync(card1, crossTeamId);
        var crossTeamPendingReviewId = await SeedReviewAsync(card1, crossTeamId, ReviewStatuses.Pending);

        // 6. systemMember：有效的專案成員列，但角色是全域系統範本 ⇒ 保留。
        var systemMemberName = $"{Prefix}_systemmember";
        var systemMemberId = await CreateUserAsync(adminToken, systemMemberName);
        var systemRoleId = (await FirstSystemRoleIdAsync()).ToString();
        await AddProjectMemberAsync(adminToken, projectA, systemMemberId, systemRoleId);
        await SeedCardAssignmentAsync(card1, systemMemberId);
        var systemMemberPendingReviewId = await SeedReviewAsync(card1, systemMemberId, ReviewStatuses.Pending);

        // 7. teamOtherPerm：專案團隊成員，但角色只有非 project./board./card. 權限
        //    （team.read）⇒ 不算專案存取權 ⇒ 孤立指派清理。
        var otherPermName = $"{Prefix}_otherperm";
        var otherPermId = await CreateUserAsync(adminToken, otherPermName);
        var teamReadRole = await CreateRoleAsync(adminToken, teamA, PermissionCodes.TeamRead);
        await AssignTeamMemberAsync(adminToken, teamA, otherPermName, teamReadRole);
        await SeedCardAssignmentAsync(card1, otherPermId);
        var otherPermPendingReviewId = await SeedReviewAsync(card1, otherPermId, ReviewStatuses.Pending);

        // 8. legacyAdmin：只有改名前的 `taskify:admin` claim（migration 先於
        //    AdminClaimSeed 執行）⇒ 仍視為 admin 保留。
        var legacyAdminName = $"{Prefix}_legacyadmin";
        var legacyAdminId = await CreateUserAsync(adminToken, legacyAdminName);
        await AddLegacyAdminClaimAsync(legacyAdminId);
        await SeedCardAssignmentAsync(card1, legacyAdminId);
        var legacyAdminPendingReviewId = await SeedReviewAsync(card1, legacyAdminId, ReviewStatuses.Pending);

        // 執行新 migration 的 Up SQL（所有 SqlOperation）。
        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        new ExposedCleanupMigration().RunUp(builder);
        var sqlOperations = builder.Operations.OfType<SqlOperation>().ToList();
        Assert.NotEmpty(sqlOperations);
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            foreach (var operation in sqlOperations)
                await db.Database.ExecuteSqlRawAsync(operation.Sql);
        }

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EntaskDbContext>();

        var cardMembers = await verifyDb.CardMembers.AsNoTracking()
            .Where(m => m.CardId == card1).Select(m => m.UserId).ToListAsync();
        Assert.DoesNotContain(orphanId, cardMembers);
        Assert.DoesNotContain(crossTeamId, cardMembers);
        Assert.DoesNotContain(otherPermId, cardMembers);
        Assert.Contains(validId, cardMembers);
        Assert.Contains(teamPermId, cardMembers);
        Assert.Contains(adminId, cardMembers);
        Assert.Contains(systemMemberId, cardMembers);
        Assert.Contains(legacyAdminId, cardMembers);

        var reviews = await verifyDb.CardReviews.IgnoreQueryFilters().AsNoTracking()
            .Where(r => r.Id == orphanPendingReviewId || r.Id == orphanAlreadyRemovedReviewId ||
                        r.Id == orphanApprovedReviewId || r.Id == orphanRejectedReviewId ||
                        r.Id == validPendingReviewId || r.Id == teamPermPendingReviewId ||
                        r.Id == adminPendingReviewId || r.Id == crossTeamPendingReviewId ||
                        r.Id == systemMemberPendingReviewId || r.Id == otherPermPendingReviewId ||
                        r.Id == legacyAdminPendingReviewId)
            .ToDictionaryAsync(r => r.Id);

        Assert.NotNull(reviews[orphanPendingReviewId].RemovedAt);
        Assert.NotNull(reviews[crossTeamPendingReviewId].RemovedAt);
        Assert.NotNull(reviews[otherPermPendingReviewId].RemovedAt);
        Assert.Equal(oldRemovedAt, reviews[orphanAlreadyRemovedReviewId].RemovedAt);
        Assert.Null(reviews[orphanApprovedReviewId].RemovedAt);
        Assert.Null(reviews[orphanRejectedReviewId].RemovedAt);
        Assert.Null(reviews[validPendingReviewId].RemovedAt);
        Assert.Null(reviews[teamPermPendingReviewId].RemovedAt);
        Assert.Null(reviews[adminPendingReviewId].RemovedAt);
        Assert.Null(reviews[systemMemberPendingReviewId].RemovedAt);
        Assert.Null(reviews[legacyAdminPendingReviewId].RemovedAt);
    }
}
