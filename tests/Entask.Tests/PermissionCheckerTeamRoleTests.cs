using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Entask.Core;
using Entask.Core.Abstractions;
using Entask.Core.Entities;
using Entask.Infrastructure.Data;

namespace Entask.Tests;

/// <summary>
/// 1.0.16 審查補強：`TeamMembers` 的團隊角色聯集（`GetEffectivePermissionsAsync` 與
/// `GetProjectEffectivePermissionsAsync` 的 teamCodes）原本不過濾 `Role.TeamId`，
/// 一列跨團隊的既有 TeamMember（TeamId = 本隊、RoleId 屬他隊自訂角色）會讓角色權限生效。
/// 修法：團隊聯集加與專案角色聯集同形的述詞（系統範本或 TeamMember 所屬團隊的自訂角色）。
/// 這裡直接寫入列模擬修法前的資料，驗證兩個聯集都不採計。
/// </summary>
[Collection("ApiTests")]
public class PermissionCheckerTeamRoleTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "tcr_" + Guid.NewGuid().ToString("N")[..8];
    private const string Password = "Password1!";
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public PermissionCheckerTeamRoleTests(ApiWebApplicationFactory factory)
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

    private async Task CreateUserAsync(string adminToken, string username)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/auth/users")
        {
            Content = JsonContent.Create(new { username, password = Password, displayName = username }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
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

    [Fact]
    public async Task CrossTeamTeamMemberRow_DoesNotContributeTeamOrProjectPermissions()
    {
        var adminToken = await AdminTokenAsync();
        var teamA = await CreateTeamAsync(adminToken, $"{Prefix}-A");
        var teamB = await CreateTeamAsync(adminToken, $"{Prefix}-B");
        var roleA = await CreateRoleAsync(adminToken, teamA, PermissionCodes.ProjectRead);
        var username = $"{Prefix}_cross";
        await CreateUserAsync(adminToken, username);

        var roleB = await CreateRoleAsync(adminToken, teamB,
            PermissionCodes.ProjectRead, PermissionCodes.TeamMemberManage);
        await AssignTeamMemberAsync(adminToken, teamB, username, roleB);
        var projectA = await CreateProjectAsync(adminToken, teamA, $"{Prefix}-專案");

        // 績效報表端點的 scope：target 是 A 隊成員；cross 若因跨團隊列被當成 A 隊主管，
        // 就會看到 target 的 A 隊卡片聚合。
        var targetName = $"{Prefix}_target";
        await CreateUserAsync(adminToken, targetName);
        await AssignTeamMemberAsync(adminToken, teamA, targetName, roleA);

        Guid userId;
        Guid targetId;
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            var user = await db.Users.FirstAsync(u => u.UserName == username);
            userId = user.Id;
            targetId = await db.Users.Where(u => u.UserName == targetName).Select(u => u.Id).SingleAsync();
            var joined = DateOnly.FromDateTime(DateTime.UtcNow);

            // 直接寫入跨團隊 TeamMember 列（TeamId = teamA、RoleId = teamB 的自訂角色）。
            db.TeamMembers.Add(new TeamMember
            {
                Id = Guid.NewGuid(),
                TeamId = Guid.Parse(teamA),
                UserId = userId,
                RoleId = Guid.Parse(roleB),
                JoinedAt = DateTime.UtcNow,
                JoinedLocalDate = joined,
            });
            await db.SaveChangesAsync();
        }

        using var checkScope = _factory.Services.CreateScope();
        var checker = checkScope.ServiceProvider.GetRequiredService<IPermissionChecker>();

        var teamCodes = await checker.GetEffectivePermissionsAsync(userId, Guid.Parse(teamA));
        Assert.DoesNotContain(PermissionCodes.ProjectRead, teamCodes);

        var projectCodes = await checker.GetProjectEffectivePermissionsAsync(userId, Guid.Parse(projectA));
        Assert.DoesNotContain(PermissionCodes.ProjectRead, projectCodes);

        // 透過端點也能觀測同一個結果（cache 在版本鍵下，此處為新 host 的第一次查詢）。
        using var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = Password }));
        await AssertOkAsync(login);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
        var userClient = _factory.CreateClient();
        userClient.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var mine = await userClient.GetAsync($"/api/permissions/mine?teamId={teamA}");
        await AssertOkAsync(mine);
        var codes = (await mine.Content.ReadFromJsonAsync<JsonElement>()).EnumerateArray()
            .Select(c => c.GetString()!).ToList();
        Assert.DoesNotContain(PermissionCodes.ProjectRead, codes);

        // 可見性述詞同樣只採計有效團隊角色列。
        using var projects = await userClient.GetAsync("/api/projects");
        await AssertOkAsync(projects);
        var rawProjects = await projects.Content.ReadAsStringAsync();
        Assert.DoesNotContain(projectA, rawProjects);

        // 團隊權限清單：不得把跨團隊列列成 teamA 的權限碼。
        using var myTeamsPerm = await userClient.GetAsync("/api/teams/my-permissions");
        await AssertOkAsync(myTeamsPerm);
        var myTeamsPermJson = await myTeamsPerm.Content.ReadFromJsonAsync<JsonElement>();
        Assert.DoesNotContain(
            myTeamsPermJson.EnumerateArray(),
            row => row.GetProperty("teamId").GetString() == teamA);
        Assert.DoesNotContain(teamA, await myTeamsPerm.Content.ReadAsStringAsync());

        // 績效報表的管理視角：跨團隊列不得讓 cross 取得 A 隊管理權限而看到 target。
        using var performance = await userClient.GetAsync($"/api/users/{targetId}/performance");
        Assert.Equal(HttpStatusCode.Forbidden, performance.StatusCode);
    }
}
