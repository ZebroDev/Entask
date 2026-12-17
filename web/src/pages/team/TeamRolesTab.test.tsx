import { beforeEach, describe, expect, it, vi } from "vitest";
import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { api } from "@/lib/api";
import { TeamRolesTab } from "./TeamRolesTab";

vi.mock("@/lib/api", () => ({
  api: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() },
}));
vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));
vi.mock("@/stores/auth", () => ({
  useAuth: (sel?: (s: { teamId: string | null }) => unknown) =>
    sel ? sel({ teamId: "t1" }) : { teamId: "t1" },
}));

interface RoleRow {
  id: string;
  name: string;
  code?: string | null;
  description?: string | null;
  isSystem: boolean;
  permissionCodes: string[];
}

function mockRoles(roles: RoleRow[]) {
  vi.mocked(api.get).mockImplementation((url: string) => {
    if (url === "/teams/t1/roles") return Promise.resolve({ data: roles });
    if (url === "/permissions/mine?teamId=t1") return Promise.resolve({ data: [] });
    return Promise.resolve({ data: [] });
  });
}

function renderTab() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={qc}>
      <TeamRolesTab teamId="t1" />
    </QueryClientProvider>,
  );
}

beforeEach(() => vi.clearAllMocks());

describe("TeamRolesTab 權限清單", () => {
  it("權限碼以在地化名稱顯示，原始碼保留在 tooltip", async () => {
    mockRoles([
      {
        id: "r1",
        name: "自訂角色",
        code: null,
        description: null,
        isSystem: false,
        permissionCodes: ["board.read", "card.comment"],
      },
    ]);
    renderTab();

    expect(await screen.findByText("檢視看板")).toBeInTheDocument();
    expect(screen.getByText("留言")).toBeInTheDocument();
    expect(screen.queryByText("board.read")).not.toBeInTheDocument();
    expect(screen.queryByText("card.comment")).not.toBeInTheDocument();
    // 原始權限碼仍可從 tooltip（title）對照 API 文件／錯誤訊息。
    expect(screen.getByTitle("board.read")).toHaveTextContent("檢視看板");
    expect(screen.getByTitle("card.comment")).toHaveTextContent("留言");
    // 名稱之間有文字分隔符（螢幕閱讀器與複製貼上不把兩個詞黏在一起）。
    expect(screen.getByTitle("board.read").parentElement).toHaveTextContent("檢視看板、留言");
  });

  it("認不得的權限碼退回顯示原始碼，不顯示空白", async () => {
    mockRoles([
      {
        id: "r2",
        name: "未來角色",
        code: null,
        description: null,
        isSystem: true,
        permissionCodes: ["future.code"],
      },
    ]);
    renderTab();

    expect(await screen.findByText("future.code")).toBeInTheDocument();
  });
});
