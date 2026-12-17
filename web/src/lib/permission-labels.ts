import i18n from "@/i18n";

/**
 * 權限分類 → 標籤。分類識別碼是**權限碼的第一段**，不是後端 `PermissionDto.category`
 * ——後者是寫進 DB 的顯示字（中文），P-C 在地化之後會隨語系改變。
 *
 * 寫成 switch 而不是查表，是被 `i18next-parser` 逼的（與 `CardActivityTab` 的 `typeLabel`
 * 同一形狀，設計 §6.1）。這張表同時是後端 `PermissionCategories` 的契約鎖
 * （`web/scripts/check-label-tables.mjs` 的第七張表）。認不得的分類原樣顯示。
 *
 * 2026-12-17 由 `RoleEditDialog.tsx` 抽到共用模組：角色頁的權限清單也要顯示在地化名稱。
 */
export const categoryLabel = (category: string) => {
  switch (category) {
    case "team":
      return i18n.t("team:permissionCategory.team");
    case "project":
      return i18n.t("team:permissionCategory.project");
    case "board":
      return i18n.t("team:permissionCategory.board");
    case "card":
      return i18n.t("team:permissionCategory.card");
    case "mindmap":
      return i18n.t("team:permissionCategory.mindmap");
    case "report":
      return i18n.t("team:permissionCategory.report");
    default:
      return category;
  }
};

/**
 * 權限說明。識別碼是**權限碼本身**（後端 `PermissionCodes`），不是 `PermissionDto.description`
 * ——後者是資料庫種子裡的中文顯示字，P-C 之前直接渲染在畫面上（`{p.description}`），
 * 是**全庫最後一處直接渲染後端顯示字的地方**。
 *
 * 與 `categoryLabel` 同一條規則：不寫成查表是被 `i18next-parser` 逼的
 * （`keepRemoved: false` 會把查表用的 key 從語系檔刪掉，畫面只顯示 key 本身）。
 * 認不得的權限碼回空字串——後端新增權限碼而前端沒補時，畫面顯示的是識別碼（左邊那一欄）
 * 而不是一句錯的說明。守門員是 `check-label-tables.mjs` 的第九張表（集合相等）。
 */
export const permissionLabel = (code: string) => {
  switch (code) {
    case "team.read":
      return i18n.t("permission:team.read");
    case "team.member.manage":
      return i18n.t("permission:team.member.manage");
    case "team.role.manage":
      return i18n.t("permission:team.role.manage");
    case "team.workcalendar.manage":
      return i18n.t("permission:team.workcalendar.manage");
    case "project.read":
      return i18n.t("permission:project.read");
    case "project.create":
      return i18n.t("permission:project.create");
    case "project.edit":
      return i18n.t("permission:project.edit");
    case "project.delete":
      return i18n.t("permission:project.delete");
    case "project.member.manage":
      return i18n.t("permission:project.member.manage");
    case "board.read":
      return i18n.t("permission:board.read");
    case "board.create":
      return i18n.t("permission:board.create");
    case "board.edit":
      return i18n.t("permission:board.edit");
    case "board.delete":
      return i18n.t("permission:board.delete");
    case "card.read":
      return i18n.t("permission:card.read");
    case "card.create":
      return i18n.t("permission:card.create");
    case "card.edit":
      return i18n.t("permission:card.edit");
    case "card.delete":
      return i18n.t("permission:card.delete");
    case "card.assign":
      return i18n.t("permission:card.assign");
    case "card.review":
      return i18n.t("permission:card.review");
    case "card.rate":
      return i18n.t("permission:card.rate");
    case "card.comment":
      return i18n.t("permission:card.comment");
    case "card.effort.update":
      return i18n.t("permission:card.effort.update");
    case "mindmap.edit":
      return i18n.t("permission:mindmap.edit");
    case "report.view":
      return i18n.t("permission:report.view");
    default:
      return "";
  }
};
