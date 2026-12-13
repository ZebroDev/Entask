using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Extensions.DependencyInjection;
using Entask.Core;
using Entask.Core.Entities;
using Entask.Infrastructure.Data;

namespace Entask.Tests;

/// <summary>
/// N16／N17（2026-12-13）。
///
/// N16：授予或編輯後的權限集合必須是**授予者**有效權限的子集；三個入口（團隊成員指派、
/// 團隊角色建立／編輯、專案成員指派）共用同一條規則，admin 豁免。沒有這條規則時，
/// 只帶 `team.member.manage` 的自訂角色可以把「團隊經理」模板指派給自己，直接取得
/// 團隊全部權限。
///
/// N17：專案角色只能是系統範本或**專案團隊**的自訂角色；`PermissionChecker` 也必須
/// 忽略跨團隊列（縱深防禦）。外部協作者的明確例外是**系統範本**——它是全域的，
/// 不需要跨團隊自訂角色。
///
/// 每一支都先紅：修法前，N16 的越權請求全部回 200；N17 的跨團隊角色被接受、
/// 且直接寫入的跨團隊列會讓權限生效。
///
/// ★ `WithDbReset()` 只在**這條 factory 第一次建 host** 時生效（`ConfigureServices`
///   只跑一次），同一個測試類別的後續測試共用同一顆 DB ⇒ 每一支都用自己的使用者名稱
///   字尾，不能依賴「每支測試都從乾淨的 DB 開始」。
/// </summary>
public class RoleGrantSubsetTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Password = "Password1!";
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;
    private readonly string _prefix = "t" + Guid.NewGuid().ToString("N")[..8];

    public RoleGrantSubsetTests(ApiWebApplicationFactory factory)
    {
        _factory = factory;
        factory.WithDbReset();
        _client = factory.CreateClient();
    }

    private string User(string name) => $"{_prefix}_{name}";

    private async Task AdminAsync()
    {
        var token = await TestAuth.GetAdminTokenAsync(_factory, _client);
        _client.DefaultRequestHeaders.Authorization = new("Bearer", token);
    }

    private static async Task AssertOkAsync(HttpResponseMessage resp)
    {
        if (resp.StatusCode != HttpStatusCode.OK)
            Assert.Fail($"expected 200, got {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
    }

    private async Task<string> CreateTeamAsync(string name)
    {
        var resp = await _client.PostAsync("/api/teams", JsonContent.Create(new { name }));
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task CreateUserAsync(string username)
    {
        var resp = await _client.PostAsync("/api/auth/users",
            JsonContent.Create(new { username, password = Password, displayName = username }));
        await AssertOkAsync(resp);
    }

    private async Task<string> CreateRoleAsync(string teamId, string name, params string[] permissionCodes)
    {
        var resp = await _client.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new { name, description = (string?)null, permissionCodes }));
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task AssignTeamMemberAsync(string teamId, string username, params string[] roleIds)
    {
        var resp = await _client.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username, roleIds }));
        await AssertOkAsync(resp);
    }

    private async Task<string> SystemRoleIdAsync(string teamId, string name)
    {
        var roles = await (await _client.GetAsync($"/api/teams/{teamId}/roles"))
            .Content.ReadFromJsonAsync<JsonElement>();
        return roles.EnumerateArray().First(r => r.GetProperty("name").GetString() == name)
            .GetProperty("id").GetString()!;
    }

    private async Task<string> CreateProjectAsync(string teamId, string name)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/projects");
        req.Headers.Add("X-Team-Id", teamId);
        req.Content = JsonContent.Create(new { name });
        var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private Guid UserId(string username)
    {
        using var scope = _factory.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<EntaskDbContext>()
            .Users.First(u => u.UserName == username).Id;
    }

    private async Task<HttpClient> LoginAsync(string username)
    {
        var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = Password }));
        await AssertOkAsync(login);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        return client;
    }

    private static async Task AssertPermissionDeniedAsync(HttpResponseMessage resp)
    {
        var body = await resp.Content.ReadAsStringAsync();
        Assert.True(resp.StatusCode == HttpStatusCode.Forbidden,
            $"expected 403, got {(int)resp.StatusCode}: {body}");
        Assert.Contains(ErrorCodes.PermissionDenied, body);
    }

    [Fact]
    public async Task TeamMemberAssign_CannotGrantPermissionsAboveOwn_ButCanGrantSubset()
    {
        await AdminAsync();
        var teamId = await CreateTeamAsync("N16 團隊");
        var narrowName = User("narrow");
        var targetName = User("target");
        await CreateUserAsync(narrowName);
        await CreateUserAsync(targetName);

        var narrowRoleId = await CreateRoleAsync(teamId, "窄權限", PermissionCodes.TeamMemberManage);
        await AssignTeamMemberAsync(teamId, narrowName, narrowRoleId);
        var managerRoleId = await SystemRoleIdAsync(teamId, "團隊經理");

        var narrow = await LoginAsync(narrowName);
        narrow.DefaultRequestHeaders.Add("X-Team-Id", teamId);

        // 團隊經理模板的權限遠多於窄角色 ⇒ 拒絕（修法前 200）。
        var escalate = await narrow.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username = targetName, roleIds = new[] { managerRoleId } }));
        await AssertPermissionDeniedAsync(escalate);

        // 只授予自己持有的窄角色 ⇒ 子集，允許。
        var subset = await narrow.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username = targetName, roleIds = new[] { narrowRoleId } }));
        await AssertOkAsync(subset);
    }

    [Fact]
    public async Task TeamRoleCreateAndEdit_CannotGrantOrAddPermissionsAboveOwn()
    {
        await AdminAsync();
        var teamId = await CreateTeamAsync("N16 角色團隊");
        var roleAdminName = User("roleadmin");
        await CreateUserAsync(roleAdminName);

        var roleAdminRoleId = await CreateRoleAsync(teamId, "角色管理", PermissionCodes.TeamRoleManage);
        await AssignTeamMemberAsync(teamId, roleAdminName, roleAdminRoleId);

        var roleAdmin = await LoginAsync(roleAdminName);
        roleAdmin.DefaultRequestHeaders.Add("X-Team-Id", teamId);

        // 建立含 team.member.manage 的角色 ⇒ 建立者沒有該權限，拒絕（修法前 200）。
        var escalateCreate = await roleAdmin.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new
            {
                name = "越權角色",
                description = (string?)null,
                permissionCodes = new[] { PermissionCodes.TeamMemberManage },
            }));
        await AssertPermissionDeniedAsync(escalateCreate);

        // 建立只含自己權限的角色 ⇒ 允許。
        var subsetCreate = await roleAdmin.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new
            {
                name = "子集角色",
                description = (string?)null,
                permissionCodes = new[] { PermissionCodes.TeamRoleManage },
            }));
        await AssertOkAsync(subsetCreate);
        var subsetRoleId = (await subsetCreate.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString()!;

        // 編輯自己的角色、加入沒有的 project.delete ⇒ 拒絕（修法前 200）。
        var escalateEdit = await roleAdmin.PutAsync($"/api/teams/{teamId}/roles/{subsetRoleId}",
            JsonContent.Create(new
            {
                name = "子集角色",
                description = (string?)null,
                permissionCodes = new[] { PermissionCodes.TeamRoleManage, PermissionCodes.ProjectDelete },
            }));
        await AssertPermissionDeniedAsync(escalateEdit);

        // 編輯後仍是子集 ⇒ 允許。
        var subsetEdit = await roleAdmin.PutAsync($"/api/teams/{teamId}/roles/{subsetRoleId}",
            JsonContent.Create(new
            {
                name = "子集角色",
                description = (string?)null,
                permissionCodes = new[] { PermissionCodes.TeamRoleManage },
            }));
        await AssertOkAsync(subsetEdit);
    }

    [Fact]
    public async Task ProjectMemberAssign_CannotGrantPermissionsAboveOwn_ButCanGrantSubset()
    {
        await AdminAsync();
        var teamId = await CreateTeamAsync("N16 專案團隊");
        var projectAdminName = User("projectadmin");
        var targetName = User("target");
        await CreateUserAsync(projectAdminName);
        await CreateUserAsync(targetName);

        var narrowRoleId = await CreateRoleAsync(teamId, "專案成員管理",
            PermissionCodes.ProjectMemberManage, PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(teamId, projectAdminName, narrowRoleId);
        var projectId = await CreateProjectAsync(teamId, "N16 專案");
        var managerRoleId = await SystemRoleIdAsync(teamId, "團隊經理");
        var targetId = UserId(targetName);

        var projectAdmin = await LoginAsync(projectAdminName);

        var escalate = await projectAdmin.PostAsync($"/api/projects/{projectId}/members",
            JsonContent.Create(new { userId = targetId, roleIds = new[] { managerRoleId } }));
        await AssertPermissionDeniedAsync(escalate);

        var subset = await projectAdmin.PostAsync($"/api/projects/{projectId}/members",
            JsonContent.Create(new { userId = targetId, roleIds = new[] { narrowRoleId } }));
        await AssertOkAsync(subset);
    }

    [Fact]
    public async Task ProjectRole_FromAnotherTeam_IsRejected_ButSystemTemplateAllowsExternalCollaborator()
    {
        await AdminAsync();
        var teamA = await CreateTeamAsync("A 團隊");
        var teamB = await CreateTeamAsync("B 團隊");
        var crossName = User("cross");
        await CreateUserAsync(crossName);

        var teamBRoleId = await CreateRoleAsync(teamB, "B 隊角色", PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(teamB, crossName, teamBRoleId);
        var projectA = await CreateProjectAsync(teamA, "A 專案");
        var crossId = UserId(crossName);

        // 跨團隊自訂角色 ⇒ 400（修法前：cross 是 B 隊成員 ⇒ 合法 ⇒ 200）。
        var crossTeam = await _client.PostAsync($"/api/projects/{projectA}/members",
            JsonContent.Create(new { userId = crossId, roleIds = new[] { teamBRoleId } }));
        Assert.Equal(HttpStatusCode.BadRequest, crossTeam.StatusCode);
        Assert.Equal(ErrorCodes.RequestInvalid, await ErrorBody.CodeOfAsync(crossTeam));

        // 外部協作者的明確例外：非專案團隊成員可以用**系統範本**加入專案。
        var engineerRoleId = await SystemRoleIdAsync(teamA, "工程師");
        var external = await _client.PostAsync($"/api/projects/{projectA}/members",
            JsonContent.Create(new { userId = crossId, roleIds = new[] { engineerRoleId } }));
        await AssertOkAsync(external);
    }

    [Fact]
    public async Task ProjectPermission_IgnoresCrossTeamRoleRows_SeededDirectly()
    {
        await AdminAsync();
        var teamA = await CreateTeamAsync("A 團隊");
        var teamB = await CreateTeamAsync("B 團隊");
        var crossName = User("cross");
        await CreateUserAsync(crossName);

        var teamBRoleId = await CreateRoleAsync(teamB, "B 隊編輯",
            PermissionCodes.ProjectEdit, PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(teamB, crossName, teamBRoleId);
        var projectA = await CreateProjectAsync(teamA, "A 專案");
        var crossId = UserId(crossName);

        // 直接寫入列，繞過端點——模擬 N15 跨團隊複製或修法前留下的資料。
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            db.ProjectMembers.Add(new ProjectMember
            {
                ProjectId = Guid.Parse(projectA),
                UserId = crossId,
                RoleId = Guid.Parse(teamBRoleId),
                JoinedAt = DateTime.UtcNow,
                JoinedLocalDate = DateOnly.FromDateTime(DateTime.UtcNow),
            });
            await db.SaveChangesAsync();
        }

        var cross = await LoginAsync(crossName);
        var resp = await cross.PutAsync($"/api/projects/{projectA}",
            JsonContent.Create(new { name = "越權更名" }));

        // 修法前：跨團隊專案角色被聯集 ⇒ project.edit 生效 ⇒ 200。
        await AssertPermissionDeniedAsync(resp);
    }
}
