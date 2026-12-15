using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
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
/// 1.0.15 審查 Low（N17 既有跨團隊列）：`PermissionChecker` 已忽略跨團隊專案角色列，
/// 但其他「是不是專案成員」的讀取面仍把它們當成員 ⇒ 專案名稱／描述出現在專案清單、
/// 可被指派卡片與審查者、同隊複製還會把列搬過去。這裡直接寫入列模擬修法前的資料，
/// 釘住讀取面的四道過濾；既有列的刪除由 migration
/// `RemoveCrossTeamProjectMemberRows` 負責。
/// </summary>
[Collection("ApiTests")]
public class CrossTeamProjectMemberResidualTests : IClassFixture<ApiWebApplicationFactory>
{
    private static readonly string Prefix = "xpm_" + Guid.NewGuid().ToString("N")[..8];
    private const string Password = "Password1!";
    private readonly ApiWebApplicationFactory _factory;
    private readonly HttpClient _client;

    public CrossTeamProjectMemberResidualTests(ApiWebApplicationFactory factory)
    {
        factory.WithDbReset();
        _factory = factory;
        _client = factory.CreateClient();
    }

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
        using var resp = await _client.PostAsync("/api/teams", JsonContent.Create(new { name }));
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task CreateUserAsync(string username)
    {
        using var resp = await _client.PostAsync("/api/auth/users",
            JsonContent.Create(new { username, password = Password, displayName = username }));
        await AssertOkAsync(resp);
    }

    private async Task<string> CreateRoleAsync(string teamId, string name, params string[] permissionCodes)
    {
        using var resp = await _client.PostAsync($"/api/teams/{teamId}/roles",
            JsonContent.Create(new { name, description = (string?)null, permissionCodes }));
        await AssertOkAsync(resp);
        return (await resp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
    }

    private async Task AssignTeamMemberAsync(string teamId, string username, params string[] roleIds)
    {
        using var resp = await _client.PutAsync($"/api/teams/{teamId}/members",
            JsonContent.Create(new { username, roleIds }));
        await AssertOkAsync(resp);
    }

    private async Task<string> CreateProjectAsync(string teamId, string name, string? description = null)
    {
        using var req = new HttpRequestMessage(HttpMethod.Post, "/api/projects");
        req.Headers.Add("X-Team-Id", teamId);
        req.Content = JsonContent.Create(new { name, description });
        using var resp = await _client.SendAsync(req);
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

    private async Task SeedCrossTeamRowAsync(Guid projectId, Guid userId, Guid roleId)
    {
        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        db.ProjectMembers.Add(new ProjectMember
        {
            ProjectId = projectId,
            UserId = userId,
            RoleId = roleId,
            JoinedAt = DateTime.UtcNow,
            JoinedLocalDate = DateOnly.FromDateTime(DateTime.UtcNow),
        });
        await db.SaveChangesAsync();
    }

    private async Task<(string CardId, string ListId)> CreateCardAsync(string projectId)
    {
        using var boardResp = await _client.PostAsync($"/api/projects/{projectId}/boards",
            JsonContent.Create(new { name = "看板" }));
        await AssertOkAsync(boardResp);
        var boardId = (await boardResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        using var listResp = await _client.PostAsync($"/api/boards/{boardId}/lists",
            JsonContent.Create(new { name = "列表" }));
        await AssertOkAsync(listResp);
        var listId = (await listResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        using var cardResp = await _client.PostAsync($"/api/lists/{listId}/cards",
            JsonContent.Create(new { title = "卡片" }));
        await AssertOkAsync(cardResp);
        var cardId = (await cardResp.Content.ReadFromJsonAsync<JsonElement>()).GetProperty("id").GetString()!;
        return (cardId, listId);
    }

    private sealed class ExposedCleanupMigration : RemoveCrossTeamProjectMemberRows
    {
        public void RunUp(MigrationBuilder builder) => Up(builder);
    }

    private async Task<(string TeamA, string TeamB, string ProjectA, string CrossName, Guid CrossId, string CrossRoleId)>
        SetupCrossTeamLegacyRowAsync(string tag, string projectName)
    {
        await AdminAsync();
        var teamA = await CreateTeamAsync($"{Prefix}-A-{tag}");
        var teamB = await CreateTeamAsync($"{Prefix}-B-{tag}");
        var crossName = $"{Prefix}_cross_{tag}";
        await CreateUserAsync(crossName);
        var crossRoleId = await CreateRoleAsync(teamB, $"{Prefix}-B-role-{tag}", PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(teamB, crossName, crossRoleId);
        var projectA = await CreateProjectAsync(teamA, projectName, "跨團隊列不該讓這段描述可見");
        var crossId = UserId(crossName);
        await SeedCrossTeamRowAsync(Guid.Parse(projectA), crossId, Guid.Parse(crossRoleId));
        return (teamA, teamB, projectA, crossName, crossId, crossRoleId);
    }

    [Fact]
    public async Task LegacyCrossTeamRow_DoesNotExposeProjectOrAllowCardAndReviewerAssignment()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var projectName = $"{Prefix}-專案-{tag}";
        var setup = await SetupCrossTeamLegacyRowAsync(tag, projectName);

        var (cardId, _) = await CreateCardAsync(setup.ProjectA);

        // ① 專案清單：跨團隊列不得讓專案名稱／描述出現在對方的 /api/projects。
        var crossClient = await LoginAsync(setup.CrossName);
        using var projectsResp = await crossClient.GetAsync("/api/projects");
        await AssertOkAsync(projectsResp);
        var rawProjects = await projectsResp.Content.ReadAsStringAsync();
        Assert.DoesNotContain(setup.ProjectA, rawProjects);
        using var projectsDoc = JsonDocument.Parse(rawProjects);
        var listed = projectsDoc.RootElement.EnumerateArray().ToList();
        Assert.DoesNotContain(listed, p => p.GetProperty("id").GetString() == setup.ProjectA);
        Assert.DoesNotContain(listed, p => p.GetProperty("name").GetString() == projectName);

        // ② 卡片成員：跨團隊列不算專案成員 ⇒ 400。
        using var membersResp = await _client.PutAsync($"/api/cards/{cardId}/members",
            JsonContent.Create(new { userIds = new[] { setup.CrossId } }));
        Assert.Equal(HttpStatusCode.BadRequest, membersResp.StatusCode);
        Assert.Equal(ErrorCodes.CardMemberNotProjectMember, await ErrorBody.CodeOfAsync(membersResp));

        // ③ 審查者：同一條不變量 ⇒ 400。
        using var reviewsResp = await _client.PutAsync($"/api/cards/{cardId}/reviews",
            JsonContent.Create(new { reviewerUserIds = new[] { setup.CrossId } }));
        Assert.Equal(HttpStatusCode.BadRequest, reviewsResp.StatusCode);
        Assert.Equal(ErrorCodes.ReviewReviewerNotProjectMember, await ErrorBody.CodeOfAsync(reviewsResp));
    }

    [Fact]
    public async Task CardCopy_DoesNotCarryLegacyCrossTeamMemberIntoCopy()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var setup = await SetupCrossTeamLegacyRowAsync(tag, $"{Prefix}-卡片複製-{tag}");
        var (cardId, _) = await CreateCardAsync(setup.ProjectA);

        // 修法前的既有資料形狀：來源卡片上已經掛著沒有有效專案成員列的跨團隊使用者。
        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            db.CardMembers.Add(new CardMember { CardId = Guid.Parse(cardId), UserId = setup.CrossId });
            await db.SaveChangesAsync();
        }

        using var copyResp = await _client.PostAsync($"/api/cards/{cardId}/copy",
            JsonContent.Create(new { targetListId = (Guid?)null }));
        await AssertOkAsync(copyResp);
        var copiedId = Guid.Parse((await copyResp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString()!);

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        var sourceMembers = await verifyDb.CardMembers.AsNoTracking()
            .Where(m => m.CardId == Guid.Parse(cardId)).Select(m => m.UserId).ToListAsync();
        var copiedMembers = await verifyDb.CardMembers.AsNoTracking()
            .Where(m => m.CardId == copiedId).Select(m => m.UserId).ToListAsync();
        Assert.Contains(setup.CrossId, sourceMembers);
        Assert.DoesNotContain(setup.CrossId, copiedMembers);
    }

    [Fact]
    public async Task CleanupMigrationSql_DeletesOnlyCrossTeamRows()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var setup = await SetupCrossTeamLegacyRowAsync(tag, $"{Prefix}-清理-{tag}");

        // 同一專案再放一列合法成員（專案所屬團隊的自訂角色）作為正向控制。
        var validName = $"{Prefix}_valid_{tag}";
        await CreateUserAsync(validName);
        var validRoleId = await CreateRoleAsync(setup.TeamA, $"{Prefix}-A-role-{tag}", PermissionCodes.ProjectRead);
        await AssignTeamMemberAsync(setup.TeamA, validName, validRoleId);
        var validId = UserId(validName);
        await SeedCrossTeamRowAsync(Guid.Parse(setup.ProjectA), validId, Guid.Parse(validRoleId));

        var builder = new MigrationBuilder("Npgsql.EntityFrameworkCore.PostgreSQL");
        new ExposedCleanupMigration().RunUp(builder);
        var sql = Assert.Single(builder.Operations.OfType<SqlOperation>()).Sql;

        using (var scope = _factory.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
            await db.Database.ExecuteSqlRawAsync(sql);
        }

        using var verifyScope = _factory.Services.CreateScope();
        var verifyDb = verifyScope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        var remaining = await verifyDb.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == Guid.Parse(setup.ProjectA))
            .Select(m => new { m.UserId, m.RoleId }).ToListAsync();
        var adminId = UserId(_factory.SeedCredentials().Username);
        Assert.DoesNotContain(remaining, m => m.UserId == setup.CrossId);
        Assert.Contains(remaining, m => m.UserId == validId && m.RoleId == Guid.Parse(validRoleId));
        Assert.Contains(remaining, m => m.UserId == adminId);
    }

    [Fact]
    public async Task SameTeamProjectCopy_DoesNotCarryLegacyCrossTeamRows()
    {
        var tag = Guid.NewGuid().ToString("N")[..6];
        var setup = await SetupCrossTeamLegacyRowAsync(tag, $"{Prefix}-複製來源-{tag}");

        using var copyReq = new HttpRequestMessage(HttpMethod.Post, $"/api/projects/{setup.ProjectA}/copy");
        copyReq.Headers.Add("X-Team-Id", setup.TeamA);
        copyReq.Content = JsonContent.Create(new { name = $"{Prefix}-複製目標-{tag}" });
        using var copyResp = await _client.SendAsync(copyReq);
        await AssertOkAsync(copyResp);
        var copiedId = Guid.Parse((await copyResp.Content.ReadFromJsonAsync<JsonElement>())
            .GetProperty("id").GetString()!);

        using var scope = _factory.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<EntaskDbContext>();
        var copied = await db.ProjectMembers.AsNoTracking()
            .Where(m => m.ProjectId == copiedId).Select(m => m.UserId).Distinct().ToListAsync();
        var adminId = UserId(_factory.SeedCredentials().Username);

        Assert.DoesNotContain(setup.CrossId, copied);
        Assert.Equal(new HashSet<Guid> { adminId }, copied.ToHashSet());
    }
}
