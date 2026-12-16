using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Entask.Core;
using Entask.Core.Entities;
using Entask.Infrastructure.Data;

namespace Entask.Tests;

/// <summary>
/// 1.0.16 審查縱深防禦：`GET /api/me/work` 原本只讀 `CardMembers`／`CardReviews`，
/// 沒有專案可見性過濾——靠跨團隊員的專案角色列留下的孤兒指派（或任何失去專案存取權的
/// 指派）仍可讀到卡片標題與專案／看板／列表名稱。修法：兩條查詢都套與 `GET /api/projects`
/// 相同的可見性述詞（admin、有效專案成員列、或專案團隊中具 project./board./card. 權限的
/// 有效團隊角色）。這裡用正向控制（有效成員／團隊權限／admin）確保不是一律隱藏。
/// </summary>
[Collection("ApiTests")]
public class UserWorkVisibilityTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "uwv_" + Guid.NewGuid().ToString("N")[..8];
    private const string Password = "Password1!";
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public UserWorkVisibilityTests(ApiWebApplicationFactory factory)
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

    private async Task<Guid> UserIdAsync(string username)
    {
        using var scope = _factory.Services.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<EntaskDbContext>()
            .Users.Where(u => u.UserName == username).Select(u => u.Id).SingleAsync();
    }

    private async Task<Guid> AddProjectMemberBySystemRoleAsync(string adminToken, string projectId, string username)
    {
        var userId = await UserIdAsync(username);
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        var roleId = await db.Roles.Where(r => r.TeamId == null).Select(r => r.Id).FirstAsync();
        using var req = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{projectId}/members")
        {
            Content = JsonContent.Create(new { userId, roleIds = new[] { roleId } }),
        };
        req.Headers.Authorization = new("Bearer", adminToken);
        using var resp = await _client.SendAsync(req);
        await AssertOkAsync(resp);
        return userId;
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
        var cardId = await PostAsync($"/api/lists/{listId}/cards", new { title });
        return Guid.Parse(cardId);
    }

    private async Task SeedCardAssignmentAndPendingReviewAsync(Guid cardId, params Guid[] userIds)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        foreach (var userId in userIds)
        {
            db.CardMembers.Add(new CardMember { CardId = cardId, UserId = userId });
            db.CardReviews.Add(new CardReview
            {
                Id = Guid.NewGuid(),
                CardId = cardId,
                ReviewerUserId = userId,
                Status = ReviewStatuses.Pending,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
        }
        await db.SaveChangesAsync();
    }

    private async Task<JsonElement> MyWorkAsync(string username, string? password = null)
    {
        using var login = await _client.PostAsync("/api/auth/login",
            JsonContent.Create(new { username, password = password ?? Password }));
        await AssertOkAsync(login);
        var token = (await login.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("accessToken").GetString()!;
        var client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new("Bearer", token);
        using var resp = await client.GetAsync("/api/me/work");
        await AssertOkAsync(resp);
        return await resp.Content.ReadFromJsonAsync<JsonElement>();
    }

    private static bool HasCard(JsonElement myWork, Guid cardId)
        => myWork.GetProperty("assignedCards").EnumerateArray()
            .Any(c => c.GetProperty("id").GetString() == cardId.ToString());

    private static bool HasPendingReview(JsonElement myWork, Guid cardId)
        => myWork.GetProperty("pendingReviews").EnumerateArray()
            .Any(r => r.GetProperty("cardId").GetString() == cardId.ToString());

    [Fact]
    public async Task OrphanCardAssignmentAndPendingReview_AreHidden_WhileValidViewersStillSee()
    {
        var adminToken = await AdminTokenAsync();
        var teamA = await CreateTeamAsync(adminToken, $"{Prefix}-A");
        var teamB = await CreateTeamAsync(adminToken, $"{Prefix}-B");
        var projectA = await CreateProjectAsync(adminToken, teamA, $"{Prefix}-專案");
        var cardId = await CreateCardAsync(adminToken, projectA, $"{Prefix}-卡片");

        var memberName = $"{Prefix}_member";
        var teamPermName = $"{Prefix}_teamperm";
        var orphanName = $"{Prefix}_orphan";
        await CreateUserAsync(adminToken, memberName);
        await CreateUserAsync(adminToken, teamPermName);
        await CreateUserAsync(adminToken, orphanName);

        var memberId = await AddProjectMemberBySystemRoleAsync(adminToken, projectA, memberName);
        var teamPermRole = await CreateRoleAsync(adminToken, teamA, PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(adminToken, teamA, teamPermName, teamPermRole);
        var teamPermId = await UserIdAsync(teamPermName);
        // orphan：B 隊成員，與 A 專案無任何有效關聯（模擬跨團隊列留下的孤兒指派）。
        var teamBRole = await CreateRoleAsync(adminToken, teamB, PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(adminToken, teamB, orphanName, teamBRole);
        var orphanId = await UserIdAsync(orphanName);
        var adminId = await UserIdAsync(_factory.SeedCredentials().Username);

        await SeedCardAssignmentAndPendingReviewAsync(cardId, memberId, teamPermId, orphanId, adminId);

        var memberWork = await MyWorkAsync(memberName);
        Assert.True(HasCard(memberWork, cardId));
        Assert.True(HasPendingReview(memberWork, cardId));

        var teamPermWork = await MyWorkAsync(teamPermName);
        Assert.True(HasCard(teamPermWork, cardId));
        Assert.True(HasPendingReview(teamPermWork, cardId));

        var orphanWork = await MyWorkAsync(orphanName);
        Assert.False(HasCard(orphanWork, cardId));
        Assert.False(HasPendingReview(orphanWork, cardId));
        Assert.Equal(0, orphanWork.GetProperty("stats").GetProperty("totalAssigned").GetInt32());
        Assert.Equal(0, orphanWork.GetProperty("stats").GetProperty("pendingReviews").GetInt32());

        var seed = _factory.SeedCredentials();
        var adminWork = await MyWorkAsync(seed.Username, seed.Password);
        Assert.True(HasCard(adminWork, cardId));
        Assert.True(HasPendingReview(adminWork, cardId));
    }
}
