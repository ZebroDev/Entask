using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entask.Core;
using Entask.Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Entask.Tests;

/// <summary>
/// N15(b)（2026-12-13 裁定）：四條複製路線的來源權限收緊為 `project.edit`，
/// 且**跨團隊**的專案複製不得搬運成員列。
///
/// 來源權限的探針刻意「擁有目標端權限、但沒有來源端 `project.edit`」：
/// 只拿一個連目標權限都沒有的使用者，改動前後都會 403，測試分不出收緊有沒有發生。
/// 每一支都用「目標留空 ⇒ 退回來源」把目標端權限留在同一個專案／團隊，
/// 於是改動前的成功路徑是 200，改動後才是 403。
/// </summary>
public class CopySourceAndMembershipTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Password = "Password1!";

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public CopySourceAndMembershipTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    // ===== 來源權限：四條路線一致 =====

    [Fact]
    public async Task CardCopy_SourceWithoutProjectEdit_Returns403()
    {
        var teamId = await SeedTeamAsync("n15-card");
        var projectId = await CreateProjectAsync(teamId, "來源專案");
        var (_, _, cardId) = await CreateBoardListCardAsync(projectId);

        // 舊的來源權限（card.read）與目標權限（card.create）都成立，只缺 project.edit。
        var token = await CreateProbeTokenAsync(teamId, "n15-card", "N15 卡片探針",
            PermissionCodes.ProjectRead, PermissionCodes.CardRead, PermissionCodes.CardCreate);

        // 控制：舊的來源權限與目標權限都在、project.edit 不在 ⇒ 403 只可能是新規則造成的。
        var permissions = await ProjectPermissionsAsync(token, projectId);
        Assert.Contains(PermissionCodes.CardRead, permissions);
        Assert.Contains(PermissionCodes.CardCreate, permissions);
        Assert.DoesNotContain(PermissionCodes.ProjectEdit, permissions);
        // 控制：card.read 成立 ⇒ 下面那個 403 不是「看不到卡片」造成的。
        Assert.Equal(HttpStatusCode.OK,
            (await SendWithTokenAsync(token, HttpMethod.Get, $"/api/cards/{cardId}")).StatusCode);

        // 目標留空 ⇒ 目標就是同一張卡所在的列表（同專案）⇒ 目標端 card.create 成立。
        await AssertPermissionDeniedAsync(
            await SendWithTokenAsync(token, HttpMethod.Post, $"/api/cards/{cardId}/copy", new { }));
    }

    [Fact]
    public async Task ListCopy_SourceWithoutProjectEdit_Returns403()
    {
        var teamId = await SeedTeamAsync("n15-list");
        var projectId = await CreateProjectAsync(teamId, "來源專案");
        var (boardId, listId, _) = await CreateBoardListCardAsync(projectId);

        // 舊的來源權限（board.read）與目標權限（board.edit）都成立，只缺 project.edit。
        var token = await CreateProbeTokenAsync(teamId, "n15-list", "N15 清單探針",
            PermissionCodes.ProjectRead, PermissionCodes.BoardRead, PermissionCodes.BoardEdit);

        var permissions = await ProjectPermissionsAsync(token, projectId);
        Assert.Contains(PermissionCodes.BoardRead, permissions);
        Assert.Contains(PermissionCodes.BoardEdit, permissions);
        Assert.DoesNotContain(PermissionCodes.ProjectEdit, permissions);

        Assert.Equal(HttpStatusCode.OK,
            (await SendWithTokenAsync(token, HttpMethod.Get, $"/api/boards/{boardId}")).StatusCode);

        // 目標留空 ⇒ 目標就是同一張看板（同專案）⇒ 目標端 board.edit 成立。
        await AssertPermissionDeniedAsync(
            await SendWithTokenAsync(token, HttpMethod.Post, $"/api/lists/{listId}/copy", new { }));
    }

    [Fact]
    public async Task BoardCopy_SourceWithoutProjectEdit_Returns403()
    {
        var teamId = await SeedTeamAsync("n15-board");
        var projectId = await CreateProjectAsync(teamId, "來源專案");
        var (boardId, _, _) = await CreateBoardListCardAsync(projectId);

        // 舊的來源權限（board.read）與目標權限（board.create）都成立，只缺 project.edit。
        var token = await CreateProbeTokenAsync(teamId, "n15-board", "N15 看板探針",
            PermissionCodes.ProjectRead, PermissionCodes.BoardRead, PermissionCodes.BoardCreate);

        var permissions = await ProjectPermissionsAsync(token, projectId);
        Assert.Contains(PermissionCodes.BoardRead, permissions);
        Assert.Contains(PermissionCodes.BoardCreate, permissions);
        Assert.DoesNotContain(PermissionCodes.ProjectEdit, permissions);

        Assert.Equal(HttpStatusCode.OK,
            (await SendWithTokenAsync(token, HttpMethod.Get, $"/api/boards/{boardId}")).StatusCode);

        // 目標留空 ⇒ 目標就是同一個專案 ⇒ 目標端 board.create 成立。
        await AssertPermissionDeniedAsync(
            await SendWithTokenAsync(token, HttpMethod.Post, $"/api/boards/{boardId}/copy", new { }));
    }

    [Fact]
    public async Task ProjectCopy_SourceWithoutProjectEdit_Returns403()
    {
        var teamId = await SeedTeamAsync("n15-project");
        var projectId = await CreateProjectAsync(teamId, "來源專案");

        // 舊的來源權限（project.read）與目標權限（project.create）都成立，只缺 project.edit。
        var token = await CreateProbeTokenAsync(teamId, "n15-project", "N15 專案探針",
            PermissionCodes.ProjectRead, PermissionCodes.ProjectCreate);

        var permissions = await ProjectPermissionsAsync(token, projectId);
        Assert.Contains(PermissionCodes.ProjectRead, permissions);
        Assert.Contains(PermissionCodes.ProjectCreate, permissions);
        Assert.DoesNotContain(PermissionCodes.ProjectEdit, permissions);

        Assert.Equal(HttpStatusCode.OK,
            (await SendWithTokenAsync(token, HttpMethod.Get, $"/api/projects/{projectId}")).StatusCode);

        // 目標團隊 = 來源團隊 ⇒ 目標端 project.create 成立。
        await AssertPermissionDeniedAsync(
            await SendWithTokenAsync(token, HttpMethod.Post, $"/api/projects/{projectId}/copy",
                new { name = "不該成立的副本" }, teamId));
    }

    // ===== 跨團隊專案複製：去成員化 =====

    [Fact]
    public async Task ProjectCopy_CrossTeam_CopiesContentWithoutMembers()
    {
        Authorize(await TestAuth.GetAdminTokenAsync(_factory, _client));
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var sourceTeamId = await CreateTeamAsync($"n15-src-{suffix}");
        var targetTeamId = await CreateTeamAsync($"n15-dst-{suffix}");
        var sourceProjectId = await CreateProjectAsync(sourceTeamId, "跨隊來源專案");
        await CreateBoardListCardAsync(sourceProjectId);

        // 來源名冊：admin（建立者，團隊經理範本）＋ 一位工程師。
        var engineerRoleId = await SystemRoleIdAsync(sourceTeamId, SystemRoleCodes.Engineer);
        var memberId = await CreateUserAsync($"n15-member-{suffix}", "來源成員");
        await AddProjectMemberAsync(sourceProjectId, memberId, engineerRoleId);

        // 操作者：來源團隊有 project.edit、目標團隊有 project.create。
        // 兩端權限各自成立 ⇒ 舊行為會把整個來源名冊搬進目標團隊的副本。
        var editorRoleId = await CreateRoleAsync(sourceTeamId, $"來源編輯 {suffix}",
            PermissionCodes.ProjectRead, PermissionCodes.ProjectEdit);
        var creatorRoleId = await CreateRoleAsync(targetTeamId, $"目標建立 {suffix}",
            PermissionCodes.ProjectCreate);
        var actorUsername = $"n15-actor-{suffix}";
        await CreateUserAsync(actorUsername, "跨隊操作者");
        await AssignTeamMemberAsync(sourceTeamId, actorUsername, editorRoleId);
        await AssignTeamMemberAsync(targetTeamId, actorUsername, creatorRoleId);
        var token = await LoginAsync(actorUsername);

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            // 控制：來源真的有名冊，後面的 Empty 才有判別力。
            Assert.Equal(2, await db.ProjectMembers.CountAsync(m => m.ProjectId == Guid.Parse(sourceProjectId)));
        }

        var resp = await SendWithTokenAsync(token, HttpMethod.Post,
            $"/api/projects/{sourceProjectId}/copy", new { name = "跨隊副本" }, targetTeamId);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var copyProjectId = (await resp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            Assert.Equal(Guid.Parse(targetTeamId), await db.Projects
                .Where(p => p.Id == copyProjectId).Select(p => p.TeamId).FirstAsync());
            // 去成員化的核心斷言：副本不得帶入來源團隊的任何成員列。
            Assert.Empty(await db.ProjectMembers.Where(m => m.ProjectId == copyProjectId).ToListAsync());
            // 內容仍完整複製（去成員化不是「什麼都不複製」）。
            Assert.Equal(1, await db.Boards.CountAsync(b => b.ProjectId == copyProjectId));
            Assert.Equal(1, await db.Cards.CountAsync(c => c.List.Board.ProjectId == copyProjectId));
            // 來源名冊不受影響：去成員化只作用在副本上。
            Assert.Equal(2, await db.ProjectMembers.CountAsync(m => m.ProjectId == Guid.Parse(sourceProjectId)));
        }
    }

    [Fact]
    public async Task ProjectCopy_SameTeam_StillCopiesMembersAndRoles()
    {
        Authorize(await TestAuth.GetAdminTokenAsync(_factory, _client));
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var teamId = await CreateTeamAsync($"n15-same-{suffix}");
        var projectId = await CreateProjectAsync(teamId, "同隊來源專案");
        await CreateBoardListCardAsync(projectId);

        var engineerRoleId = await SystemRoleIdAsync(teamId, SystemRoleCodes.Engineer);
        var memberId = await CreateUserAsync($"n15-same-member-{suffix}", "同隊成員");
        await AddProjectMemberAsync(projectId, memberId, engineerRoleId);

        var actorRoleId = await CreateRoleAsync(teamId, $"同隊建立 {suffix}",
            PermissionCodes.ProjectRead, PermissionCodes.ProjectEdit, PermissionCodes.ProjectCreate);
        var actorUsername = $"n15-same-actor-{suffix}";
        await CreateUserAsync(actorUsername, "同隊操作者");
        await AssignTeamMemberAsync(teamId, actorUsername, actorRoleId);
        var token = await LoginAsync(actorUsername);

        var resp = await SendWithTokenAsync(token, HttpMethod.Post,
            $"/api/projects/{projectId}/copy", new { name = "同隊副本" }, teamId);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var copyProjectId = (await resp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetGuid();

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            var sourceUserIds = await db.ProjectMembers.Where(m => m.ProjectId == Guid.Parse(projectId))
                .Select(m => m.UserId).OrderBy(id => id).ToListAsync();
            var copyUserIds = await db.ProjectMembers.Where(m => m.ProjectId == copyProjectId)
                .Select(m => m.UserId).OrderBy(id => id).ToListAsync();
            Assert.Equal(sourceUserIds, copyUserIds);

            // 同隊的自訂角色只對同隊專案有效 ⇒ 角色原樣保留是合法的。
            var sourceRoleIds = await db.ProjectMembers.Where(m => m.ProjectId == Guid.Parse(projectId))
                .Select(m => m.RoleId).OrderBy(id => id).ToListAsync();
            var copyRoleIds = await db.ProjectMembers.Where(m => m.ProjectId == copyProjectId)
                .Select(m => m.RoleId).OrderBy(id => id).ToListAsync();
            Assert.Equal(sourceRoleIds, copyRoleIds);
        }
    }

    // ===== helpers =====

    private async Task<string> SeedTeamAsync(string prefix)
    {
        Authorize(await TestAuth.GetAdminTokenAsync(_factory, _client));
        return await CreateTeamAsync($"{prefix}-team-{Guid.NewGuid().ToString("N")[..8]}");
    }

    /// <summary>建立一位自訂團隊角色成員並回傳她的 token。角色權限碼是精確集合，
    /// 不會因為其他角色而意外取得 project.edit。</summary>
    private async Task<string> CreateProbeTokenAsync(string teamId, string prefix, string displayName,
        params string[] permissionCodes)
    {
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var roleId = await CreateRoleAsync(teamId, $"{prefix} 角色 {suffix}", permissionCodes);
        var username = $"{prefix}-{suffix}";
        await CreateUserAsync(username, displayName);
        await AssignTeamMemberAsync(teamId, username, roleId);
        return await LoginAsync(username);
    }

    private void Authorize(string token) =>
        _client.DefaultRequestHeaders.Authorization = new("Bearer", token);

    private async Task<string> CreateTeamAsync(string name) =>
        (await ReadJsonAsync(await _client.PostAsync("/api/teams", JsonContent.Create(new { name }))))
        .GetProperty("id").GetString()!;

    private async Task<string> CreateProjectAsync(string teamId, string name)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/projects");
        request.Headers.Add("X-Team-Id", teamId);
        request.Content = JsonContent.Create(new { name });
        return (await ReadJsonAsync(await _client.SendAsync(request))).GetProperty("id").GetString()!;
    }

    private async Task<(string BoardId, string ListId, string CardId)> CreateBoardListCardAsync(string projectId)
    {
        var board = await ReadJsonAsync(await _client.PostAsync($"/api/projects/{projectId}/boards",
            JsonContent.Create(new { name = "看板" })));
        var boardId = board.GetProperty("id").GetString()!;
        var list = await ReadJsonAsync(await _client.PostAsync($"/api/boards/{boardId}/lists",
            JsonContent.Create(new { name = "列表" })));
        var listId = list.GetProperty("id").GetString()!;
        var card = await ReadJsonAsync(await _client.PostAsync($"/api/lists/{listId}/cards",
            JsonContent.Create(new { title = "卡片" })));
        return (boardId, listId, card.GetProperty("id").GetString()!);
    }

    private async Task<Guid> CreateUserAsync(string username, string displayName) =>
        (await ReadJsonAsync(await _client.PostAsync("/api/auth/users",
            JsonContent.Create(new { username, password = Password, displayName }))))
        .GetProperty("userId").GetGuid();

    private async Task<string> CreateRoleAsync(string teamId, string name, params string[] permissionCodes) =>
        (await ReadJsonAsync(await _client.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new { name, permissionCodes }))))
        .GetProperty("id").GetString()!;

    private async Task<string> SystemRoleIdAsync(string teamId, string code)
    {
        var roles = await ReadJsonAsync(await _client.GetAsync($"/api/teams/{teamId}/roles"));
        return roles.EnumerateArray()
            .First(r => r.GetProperty("code").GetString() == code)
            .GetProperty("id").GetString()!;
    }

    private async Task AssignTeamMemberAsync(string teamId, string username, string roleId)
    {
        var resp = await _client.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username, roleIds = new[] { roleId } }));
        Assert.True(resp.IsSuccessStatusCode, $"指派團隊角色失敗：HTTP {(int)resp.StatusCode}");
    }

    private async Task AddProjectMemberAsync(string projectId, Guid userId, string roleId)
    {
        var resp = await _client.PostAsync($"/api/projects/{projectId}/members",
            JsonContent.Create(new { userId, roleIds = new[] { roleId } }));
        Assert.True(resp.IsSuccessStatusCode, $"指派專案角色失敗：HTTP {(int)resp.StatusCode}");
    }

    /// <summary>直接讀專案有效權限：比「某個 200 代表她有某個權限」更精確，
    /// 也讓 403 的來源（篩選器 vs 手寫站點）可以逐權限碼歸因。</summary>
    private async Task<HashSet<string>> ProjectPermissionsAsync(string token, string projectId)
    {
        var resp = await SendWithTokenAsync(token, HttpMethod.Get, $"/api/projects/{projectId}/permissions/mine");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>())
            .EnumerateArray().Select(c => c.GetString()!).ToHashSet();
    }

    private async Task<string> LoginAsync(string username) =>
        (await ReadJsonAsync(await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = Password }))))
        .GetProperty("accessToken").GetString()!;

    private async Task<HttpResponseMessage> SendWithTokenAsync(string token, HttpMethod method, string url,
        object? body = null, string? teamHeader = null)
    {
        var request = new HttpRequestMessage(method, url);
        request.Headers.Authorization = new("Bearer", token);
        if (teamHeader is not null) request.Headers.Add("X-Team-Id", teamHeader);
        if (body is not null) request.Content = JsonContent.Create(body);
        return await _client.SendAsync(request);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage resp)
    {
        Assert.True(resp.IsSuccessStatusCode, $"HTTP {(int)resp.StatusCode}: {await resp.Content.ReadAsStringAsync()}");
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    // 斷言釘的是 **wire 上的字面值**（不是 `ErrorCodes.PermissionDenied` 常數）：
    // 常數值被改掉時，用常數寫的斷言會跟著改、靜默通過。
    private static async Task AssertPermissionDeniedAsync(HttpResponseMessage resp)
    {
        Assert.Equal(HttpStatusCode.Forbidden, resp.StatusCode);
        Assert.Equal("permission.denied",
            (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("code").GetString());
    }
}
