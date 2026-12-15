using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Entask.Infrastructure.Migrations
{
    /// <inheritdoc />
    public partial class RemoveCrossTeamProjectMemberRows : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1.0.15 審查 Low（N17 殘留）：`RoleIdsValidAsync` 與 `PermissionChecker` 已不再接受／
            // 採計跨團隊專案角色列，但既有列仍在：`GET /api/projects` 這類「是不是專案成員」的
            // 讀取面仍把它們當成成員（專案名稱／描述可見、可被指派卡片／審查者），同隊專案複製
            // 也會原樣搬過去。這是**一次性資料清理**，條件與 N17 盤點 SQL ① 逐字相同：
            // 角色是團隊自訂（TeamId 非 null）且角色團隊 ≠ 專案所屬團隊。
            // 不可逆（已經被當成無效列的資料不保留）；Down 刻意留成 no-op。
            migrationBuilder.Sql("""
                DELETE FROM "ProjectMembers" AS pm
                USING "Roles" AS r, "Projects" AS p
                WHERE pm."RoleId" = r."Id"
                  AND pm."ProjectId" = p."Id"
                  AND r."TeamId" IS NOT NULL
                  AND r."TeamId" <> p."TeamId";
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            // 回不去：刪掉的跨團隊列原本就不該生效，沒有安全的還原來源。
        }
    }
}
