using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Entask.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveOrphanCardAssignments : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1.0.16 審查：前一支 migration（RemoveCrossTeamProjectMemberRows）刪掉了無效的
            // 跨團隊 ProjectMembers 列，但「僅靠那些列成立」的 CardMembers／CardReviews 指派
            // 仍在——它們會讓失去專案存取權的使用者繼續收到通知、計入報表，並在 /me/work
            // 讀到卡片資訊。這是**一次性資料清理**，條件比照專案可見性述詞：
            // 保留「有效 ProjectMember 列（角色是系統範本或專案團隊的自訂角色）」、
            // 「專案團隊中具 project./board./card. 權限的有效 TeamMember 列」與 admin。
            // 其餘孤立指派：CardMembers 硬刪；CardReviews 只把現任 Pending 列軟刪
            // （設 RemovedAt，更新時間語意不變），Approved／Rejected 與已軟刪列保留
            // （FPY 歷史與分母）。admin 判定同時接受舊改名前的 `taskify:admin` claim：
            // migration 在 AdminClaimSeed 之前執行，還原自舊備份的資料庫可能尚未轉換。
            // 不可逆；Down 刻意留成 no-op。
            migrationBuilder.Sql("""
                DELETE FROM "CardMembers" AS cm
                USING "Cards" AS c, "Lists" AS l, "Boards" AS b, "Projects" AS p
                WHERE cm."CardId" = c."Id"
                  AND c."ListId" = l."Id"
                  AND l."BoardId" = b."Id"
                  AND b."ProjectId" = p."Id"
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "ProjectMembers" AS pm
                      JOIN "Roles" AS r ON r."Id" = pm."RoleId"
                      WHERE pm."ProjectId" = p."Id"
                        AND pm."UserId" = cm."UserId"
                        AND (r."TeamId" IS NULL OR r."TeamId" = p."TeamId"))
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "TeamMembers" AS tm
                      JOIN "Roles" AS tr ON tr."Id" = tm."RoleId"
                      JOIN "RolePermissions" AS rp ON rp."RoleId" = tr."Id"
                      JOIN "Permissions" AS perm ON perm."Id" = rp."PermissionId"
                      WHERE tm."TeamId" = p."TeamId"
                        AND tm."UserId" = cm."UserId"
                        AND (tr."TeamId" IS NULL OR tr."TeamId" = tm."TeamId")
                        AND (perm."Code" LIKE 'project.%'
                             OR perm."Code" LIKE 'board.%'
                             OR perm."Code" LIKE 'card.%'))
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "AspNetUserClaims" AS uc
                      WHERE uc."UserId" = cm."UserId"
                        AND ((uc."ClaimType" = 'entask:admin' AND uc."ClaimValue" = 'true')
                             OR uc."ClaimType" = 'taskify:admin'));
                """);

            migrationBuilder.Sql("""
                UPDATE "CardReviews" AS cr
                SET "RemovedAt" = now()
                FROM "Cards" AS c, "Lists" AS l, "Boards" AS b, "Projects" AS p
                WHERE cr."CardId" = c."Id"
                  AND c."ListId" = l."Id"
                  AND l."BoardId" = b."Id"
                  AND b."ProjectId" = p."Id"
                  AND cr."RemovedAt" IS NULL
                  AND cr."Status" = 'pending'
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "ProjectMembers" AS pm
                      JOIN "Roles" AS r ON r."Id" = pm."RoleId"
                      WHERE pm."ProjectId" = p."Id"
                        AND pm."UserId" = cr."ReviewerUserId"
                        AND (r."TeamId" IS NULL OR r."TeamId" = p."TeamId"))
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "TeamMembers" AS tm
                      JOIN "Roles" AS tr ON tr."Id" = tm."RoleId"
                      JOIN "RolePermissions" AS rp ON rp."RoleId" = tr."Id"
                      JOIN "Permissions" AS perm ON perm."Id" = rp."PermissionId"
                      WHERE tm."TeamId" = p."TeamId"
                        AND tm."UserId" = cr."ReviewerUserId"
                        AND (tr."TeamId" IS NULL OR tr."TeamId" = tm."TeamId")
                        AND (perm."Code" LIKE 'project.%'
                             OR perm."Code" LIKE 'board.%'
                             OR perm."Code" LIKE 'card.%'))
                  AND NOT EXISTS (
                      SELECT 1
                      FROM "AspNetUserClaims" AS uc
                      WHERE uc."UserId" = cr."ReviewerUserId"
                        AND ((uc."ClaimType" = 'entask:admin' AND uc."ClaimValue" = 'true')
                             OR uc."ClaimType" = 'taskify:admin'));
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 回不去：被刪除的孤立指派原本就不該生效，軟刪的審查列沒有安全還原來源。
        }
    }
}
