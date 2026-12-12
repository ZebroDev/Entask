using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Entask.Core;

namespace Entask.Tests;

/// <summary>
/// `GET /api/users/{userId}/performance` 的授權範圍（M1）：
/// 主管視角只應看到「自己管理、且目標也在其中」的團隊專案；本人與 admin 仍看全部。
/// 這三種視角共用同一支查詢，差別只在 `cardsQuery` 有沒有團隊述詞——
/// 少了它，A 團隊主管會看到目標在 B 團隊的卡片聚合（TeamReportEndpoints.cs）。
/// </summary>
[Collection("ApiTests")]
public class PerformanceScopeTests : IClassFixture<ApiWebApplicationFactory>
{
    private const string Password = "Password1!";

    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public PerformanceScopeTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

    [Fact]
    public async Task Manager_SeesOnlyCardsFromSharedManagedTeam()
    {
        var (managerToken, _, targetId) = await SeedCrossTeamScenarioAsync();

        var json = await GetPerformanceAsync(managerToken, targetId);

        // 目標在 A、B 兩隊各有一張卡；主管只在 A 隊有 team.member.manage。
        // 沒有團隊述詞時這裡會是 2（＝跨團隊外洩）。
        Assert.Equal(1, json.GetProperty("totalCards").GetInt32());
        Assert.Equal(1, json.GetProperty("completedCards").GetInt32());
    }

    [Fact]
    public async Task SelfAndAdmin_SeeAllCards()
    {
        var (_, targetToken, targetId) = await SeedCrossTeamScenarioAsync();

        var self = await GetPerformanceAsync(targetToken, targetId);
        Assert.Equal(2, self.GetProperty("totalCards").GetInt32());
        Assert.Equal(2, self.GetProperty("completedCards").GetInt32());

        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        var admin = await GetPerformanceAsync(adminToken, targetId);
        Assert.Equal(2, admin.GetProperty("totalCards").GetInt32());
        Assert.Equal(2, admin.GetProperty("completedCards").GetInt32());
    }

    /// <summary>
    /// 建立 A／B 兩隊、一位只在 A 隊有 `team.member.manage` 的主管、一位同時在 A／B 兩隊的目標。
    /// 目標在兩隊的專案各有一張已交付的卡片。全程以 admin 建立資料（admin 由兩個權限 filter
    /// 直接放行），最後分別以主管／目標登入取得 token。
    /// </summary>
    private async Task<(string ManagerToken, string TargetToken, Guid TargetId)> SeedCrossTeamScenarioAsync()
    {
        var adminToken = await TestAuth.GetAdminTokenAsync(_factory, _client);
        Authorize(adminToken);

        // 同一個 fixture 的 DB 只在第一支測試建 host 時重置一次；後續測試共用同一個庫，
        // 所以帳號名必須唯一（`UserName` 有 unique index）。
        var suffix = Guid.NewGuid().ToString("N")[..8];
        var targetUsername = $"perf-target-{suffix}";
        var managerUsername = $"perf-manager-{suffix}";

        var targetId = await CreateUserAsync(targetUsername, "績效目標");
        await CreateUserAsync(managerUsername, "績效主管");

        var teamA = await CreateTeamAsync($"Team A {suffix}");
        var teamB = await CreateTeamAsync($"Team B {suffix}");

        var managerRoleA = await CreateRoleAsync(teamA, "Manager A", PermissionCodes.TeamMemberManage);
        var memberRoleA = await CreateRoleAsync(teamA, "Member A");
        var memberRoleB = await CreateRoleAsync(teamB, "Member B");

        await AssignTeamMemberAsync(teamA, managerUsername, managerRoleA);
        await AssignTeamMemberAsync(teamA, targetUsername, memberRoleA);
        await AssignTeamMemberAsync(teamB, targetUsername, memberRoleB);

        var projectA = await CreateProjectAsync(teamA, "Project A");
        var projectB = await CreateProjectAsync(teamB, "Project B");

        await AddProjectMemberAsync(projectA, targetId, memberRoleA);
        await AddProjectMemberAsync(projectB, targetId, memberRoleB);

        var cardA = await CreateCardAsync(projectA, "Card A");
        var cardB = await CreateCardAsync(projectB, "Card B");

        await AssignCardMemberAsync(cardA, targetId);
        await AssignCardMemberAsync(cardB, targetId);
        await CompleteCardAsync(cardA);
        await CompleteCardAsync(cardB);

        return (await LoginAsync(managerUsername), await LoginAsync(targetUsername), targetId);
    }

    private void Authorize(string token) =>
        _client.DefaultRequestHeaders.Authorization = new("Bearer", token);

    private async Task<Guid> CreateUserAsync(string username, string displayName)
    {
        var json = await ReadJsonAsync(await _client.PostAsync("/api/auth/users",
            JsonContent.Create(new { username, password = Password, displayName })));
        return json.GetProperty("userId").GetGuid();
    }

    private async Task<string> CreateTeamAsync(string name) =>
        (await ReadJsonAsync(await _client.PostAsync("/api/teams", JsonContent.Create(new { name }))))
        .GetProperty("id").GetString()!;

    private async Task<string> CreateRoleAsync(string teamId, string name, params string[] permissionCodes) =>
        (await ReadJsonAsync(await _client.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new { name, permissionCodes }))))
        .GetProperty("id").GetString()!;

    private async Task AssignTeamMemberAsync(string teamId, string username, string roleId) =>
        await EnsureSuccessAsync(await _client.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username, roleIds = new[] { roleId } })));

    private async Task<string> CreateProjectAsync(string teamId, string name)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/projects");
        request.Headers.Add("X-Team-Id", teamId);
        request.Content = JsonContent.Create(new { name });
        return (await ReadJsonAsync(await _client.SendAsync(request))).GetProperty("id").GetString()!;
    }

    private async Task AddProjectMemberAsync(string projectId, Guid userId, string roleId) =>
        await EnsureSuccessAsync(await _client.PostAsync($"/api/projects/{projectId}/members",
            JsonContent.Create(new { userId, roleIds = new[] { roleId } })));

    private async Task<string> CreateCardAsync(string projectId, string title)
    {
        var boardId = (await ReadJsonAsync(await _client.PostAsync($"/api/projects/{projectId}/boards",
            JsonContent.Create(new { name = "Board" })))).GetProperty("id").GetString()!;
        var listId = (await ReadJsonAsync(await _client.PostAsync($"/api/boards/{boardId}/lists",
            JsonContent.Create(new { name = "List" })))).GetProperty("id").GetString()!;
        return (await ReadJsonAsync(await _client.PostAsync($"/api/lists/{listId}/cards",
            JsonContent.Create(new { title })))).GetProperty("id").GetString()!;
    }

    private async Task AssignCardMemberAsync(string cardId, Guid userId) =>
        _ = await ReadJsonAsync(await _client.PutAsync($"/api/cards/{cardId}/members",
            JsonContent.Create(new { userIds = new[] { userId } })));

    private async Task CompleteCardAsync(string cardId) =>
        _ = await ReadJsonAsync(await _client.PutAsync($"/api/cards/{cardId}/completion",
            JsonContent.Create(new { isCompleted = true })));

    private async Task<string> LoginAsync(string username)
    {
        var json = await ReadJsonAsync(await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = Password })));
        return json.GetProperty("accessToken").GetString()!;
    }

    private async Task<JsonElement> GetPerformanceAsync(string token, Guid userId)
    {
        Authorize(token);
        var response = await _client.GetAsync($"/api/users/{userId}/performance");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await ReadJsonAsync(response);
    }

    private static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.StatusCode}: {body}");
        return JsonSerializer.Deserialize<JsonElement>(body);
    }

    private static async Task EnsureSuccessAsync(HttpResponseMessage response)
    {
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.IsSuccessStatusCode, $"{(int)response.StatusCode} {response.StatusCode}: {body}");
    }
}
