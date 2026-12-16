using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using Entask.Api.Dtos;
using Entask.Core;
using Entask.Identity;
using Entask.Infrastructure.Data;

namespace Entask.Api.Endpoints;

public static class UserWorkEndpoints
{
    public static IEndpointRouteBuilder MapUserWork(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/me/work", GetMyWork)
           .RequireAuthorization();

        return app;
    }

    private static async Task<IResult> GetMyWork(
        EntaskDbContext db,
        ClaimsPrincipal principal)
    {
        var userId = BoardEndpoints.CurrentUserId(principal);
        var isAdmin = principal.FindFirstValue(AdminClaim.Type) == AdminClaim.Value;
        var utcNow = DateTime.UtcNow;
        var todayStart = utcNow.Date;
        var todayEnd = todayStart.AddDays(1);

        // 1.0.16 審查縱深防禦：卡片與待審清單都要套與 `GET /api/projects` 相同的可見性述詞
        // （admin、有效專案成員列、或專案團隊中具 project./board./card. 權限的有效團隊角色）。
        // 否則失去專案存取權的孤兒指派仍會從這裡讀到卡片標題與專案／看板／列表名稱。
        var cards = await db.Cards
            .Where(c => !c.IsArchived && c.Members.Any(m => m.UserId == userId))
            .Where(c => isAdmin ||
                db.ProjectMembers.EffectiveOnly().Any(m => m.ProjectId == c.List.Board.ProjectId && m.UserId == userId) ||
                db.TeamMembers.EffectiveRoleOnly().Any(m => m.TeamId == c.List.Board.Project.TeamId && m.UserId == userId &&
                    m.Role.RolePermissions.Any(rp =>
                        rp.Permission.Code.StartsWith("project.") ||
                        rp.Permission.Code.StartsWith("board.") ||
                        rp.Permission.Code.StartsWith("card."))))
            .OrderBy(c => c.CompletedAt != null)
            .ThenBy(c => c.DueAt == null)
            .ThenBy(c => c.DueAt)
            .Select(c => new MyWorkCardItem(
                c.Id,
                c.Title,
                c.List.Board.ProjectId,
                c.List.Board.Project.Name,
                c.List.BoardId,
                c.List.Board.Name,
                c.ListId,
                c.List.Name,
                c.DueAt,
                c.CompletedAt,
                c.DueAt.HasValue && c.DueAt < utcNow && c.CompletedAt == null,
                c.Labels.Select(l => l.Label.Name).ToList(),
                c.Checklists.SelectMany(ch => ch.Items).Count(),
                c.Checklists.SelectMany(ch => ch.Items).Count(i => i.IsChecked)
            ))
            .ToListAsync();

        var pendingReviews = await db.CardReviews
            .Where(r => r.ReviewerUserId == userId && r.Status == ReviewStatuses.Pending && !r.Card.IsArchived)
            .Where(r => isAdmin ||
                db.ProjectMembers.EffectiveOnly().Any(m => m.ProjectId == r.Card.List.Board.ProjectId && m.UserId == userId) ||
                db.TeamMembers.EffectiveRoleOnly().Any(m => m.TeamId == r.Card.List.Board.Project.TeamId && m.UserId == userId &&
                    m.Role.RolePermissions.Any(rp =>
                        rp.Permission.Code.StartsWith("project.") ||
                        rp.Permission.Code.StartsWith("board.") ||
                        rp.Permission.Code.StartsWith("card."))))
            .OrderBy(r => r.Card.DueAt == null)
            .ThenBy(r => r.Card.DueAt)
            .Select(r => new MyPendingReviewItem(
                r.CardId,
                r.Card.Title,
                r.Card.List.Board.ProjectId,
                r.Card.List.Board.Project.Name,
                r.Card.List.BoardId,
                r.Card.List.Board.Name,
                r.Card.DueAt,
                r.Status
            ))
            .ToListAsync();

        var totalAssigned = cards.Count;
        var dueToday = cards.Count(c => c.DueAt.HasValue && c.DueAt.Value >= todayStart && c.DueAt.Value < todayEnd && c.CompletedAt == null);
        var overdue = cards.Count(c => c.IsOverdue);
        var inProgress = cards.Count(c => c.CompletedAt == null);
        var completed = cards.Count(c => c.CompletedAt != null);
        var pendingReviewCount = pendingReviews.Count;

        var stats = new MyWorkStats(totalAssigned, dueToday, overdue, inProgress, completed, pendingReviewCount);
        return Results.Ok(new MyWorkResponse(cards, pendingReviews, stats));
    }
}
