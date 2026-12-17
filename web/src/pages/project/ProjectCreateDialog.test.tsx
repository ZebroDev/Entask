import { beforeEach, describe, expect, it, vi } from "vitest";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { api } from "@/lib/api";
import { toast } from "sonner";
import { ProjectCreateDialog } from "./ProjectCreateDialog";

vi.mock("@/lib/api", () => ({
  api: { get: vi.fn(), post: vi.fn(), put: vi.fn(), delete: vi.fn() },
}));
vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

const auth = vi.hoisted(() => ({ teamId: "t1" as string | null }));
vi.mock("@/stores/auth", () => ({
  useAuth: (sel?: (s: { teamId: string | null; user: null }) => unknown) =>
    sel
      ? sel({ teamId: auth.teamId, user: null })
      : { teamId: auth.teamId, user: null },
}));

interface TeamRow {
  id: string;
  name: string;
}

function mockTeams(teams: TeamRow[], permissions: { teamId: string; codes: string[] }[]) {
  vi.mocked(api.get).mockImplementation((url: string) => {
    if (url === "/teams") return Promise.resolve({ data: teams });
    if (url === "/teams/my-permissions") return Promise.resolve({ data: permissions });
    return Promise.resolve({ data: [] });
  });
}

function renderDialog() {
  const qc = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const ui = (open: boolean) => (
    <QueryClientProvider client={qc}>
      <ProjectCreateDialog open={open} onOpenChange={vi.fn()} onCreated={vi.fn()} />
    </QueryClientProvider>
  );
  const view = render(ui(true));
  return { qc, setOpen: (open: boolean) => view.rerender(ui(open)) };
}

/** 等對話框的權限查詢落地（兩個 bulk 請求都打過）並讓預選 effect 跑完。 */
async function waitForEligible() {
  await waitFor(() => {
    expect(api.get).toHaveBeenCalledWith("/teams");
    expect(api.get).toHaveBeenCalledWith("/teams/my-permissions");
  });
  await act(async () => {});
}

function fillNameAndSubmit() {
  fireEvent.change(screen.getByLabelText("專案名稱"), { target: { value: "新專案" } });
  fireEvent.click(screen.getByRole("button", { name: "建立" }));
}

beforeEach(() => {
  vi.clearAllMocks();
  auth.teamId = "t1";
  vi.mocked(api.post).mockResolvedValue({ data: { id: "p9", teamId: "t1", name: "新專案" } });
});

describe("ProjectCreateDialog 團隊預選", () => {
  it("目前團隊有 project.create 時自動預選，不必手動選就送出目前團隊", async () => {
    mockTeams(
      [
        { id: "t1", name: "核心團隊" },
        { id: "t2", name: "其他團隊" },
      ],
      [
        { teamId: "t1", codes: ["project.create"] },
        { teamId: "t2", codes: ["project.create"] },
      ],
    );
    renderDialog();
    await waitForEligible();

    fillNameAndSubmit();

    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith(
        "/projects",
        expect.objectContaining({ name: "新專案" }),
        { headers: { "X-Team-Id": "t1" } },
      ),
    );
  });

  it("目前團隊沒有權限但只有一個可建立團隊時，預選該團隊", async () => {
    auth.teamId = "t1";
    mockTeams(
      [
        { id: "t1", name: "目前團隊" },
        { id: "t2", name: "唯一可建團隊" },
      ],
      [
        { teamId: "t1", codes: ["project.read"] },
        { teamId: "t2", codes: ["project.create"] },
      ],
    );
    renderDialog();
    await waitForEligible();

    fillNameAndSubmit();

    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith(
        "/projects",
        expect.objectContaining({ name: "新專案" }),
        { headers: { "X-Team-Id": "t2" } },
      ),
    );
  });

  it("多個可建立團隊且目前團隊不在其中時不預選，要求使用者選擇", async () => {
    auth.teamId = "t1";
    mockTeams(
      [
        { id: "t1", name: "目前團隊" },
        { id: "t2", name: "團隊二" },
        { id: "t3", name: "團隊三" },
      ],
      [
        { teamId: "t1", codes: ["project.read"] },
        { teamId: "t2", codes: ["project.create"] },
        { teamId: "t3", codes: ["project.create"] },
      ],
    );
    renderDialog();
    await waitForEligible();

    fillNameAndSubmit();

    await waitFor(() => expect(toast.error).toHaveBeenCalledWith("請選擇所屬團隊"));
    expect(api.post).not.toHaveBeenCalled();
  });

  it("使用者手動改選團隊後，以手選的團隊送出", async () => {
    mockTeams(
      [
        { id: "t1", name: "核心團隊" },
        { id: "t2", name: "其他團隊" },
      ],
      [
        { teamId: "t1", codes: ["project.create"] },
        { teamId: "t2", codes: ["project.create"] },
      ],
    );
    renderDialog();
    await waitForEligible();

    const dialog = screen.getByRole("dialog");
    fireEvent.click(within(dialog).getByRole("combobox"));
    fireEvent.click(await screen.findByRole("option", { name: "其他團隊" }));
    fillNameAndSubmit();

    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith(
        "/projects",
        expect.objectContaining({ name: "新專案" }),
        { headers: { "X-Team-Id": "t2" } },
      ),
    );
  });

  it("關閉再開啟時重設預選，不沿用上次手選的團隊", async () => {
    mockTeams(
      [
        { id: "t1", name: "核心團隊" },
        { id: "t2", name: "其他團隊" },
      ],
      [
        { teamId: "t1", codes: ["project.create"] },
        { teamId: "t2", codes: ["project.create"] },
      ],
    );
    const { setOpen } = renderDialog();
    await waitForEligible();

    const dialog = screen.getByRole("dialog");
    fireEvent.click(within(dialog).getByRole("combobox"));
    fireEvent.click(await screen.findByRole("option", { name: "其他團隊" }));

    setOpen(false);
    setOpen(true);
    await waitForEligible();

    fillNameAndSubmit();
    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith(
        "/projects",
        expect.objectContaining({ name: "新專案" }),
        { headers: { "X-Team-Id": "t1" } },
      ),
    );
  });

  it("重新開啟時等待背景重取數，以新清單預選而非快取", async () => {
    let phase = 1;
    let resolveTeams!: (v: unknown) => void;
    let resolvePerms!: (v: unknown) => void;
    vi.mocked(api.get).mockImplementation((url: string) => {
      if (phase === 1) {
        if (url === "/teams") {
          return Promise.resolve({
            data: [
              { id: "t1", name: "核心團隊" },
              { id: "t2", name: "其他團隊" },
            ],
          });
        }
        if (url === "/teams/my-permissions") {
          return Promise.resolve({
            data: [
              { teamId: "t1", codes: ["project.create"] },
              { teamId: "t2", codes: ["project.create"] },
            ],
          });
        }
        return Promise.resolve({ data: [] });
      }
      if (url === "/teams") return new Promise((resolve) => { resolveTeams = resolve; });
      if (url === "/teams/my-permissions") return new Promise((resolve) => { resolvePerms = resolve; });
      return Promise.resolve({ data: [] });
    });

    const { setOpen } = renderDialog();
    await waitForEligible();

    setOpen(false);
    phase = 2;
    setOpen(true);

    await waitFor(() => expect(resolveTeams).toBeTypeOf("function"));
    resolveTeams({ data: [{ id: "t2", name: "其他團隊" }] });
    await waitFor(() => expect(resolvePerms).toBeTypeOf("function"));
    resolvePerms({ data: [{ teamId: "t2", codes: ["project.create"] }] });
    await waitForEligible();

    fillNameAndSubmit();
    await waitFor(() =>
      expect(api.post).toHaveBeenCalledWith(
        "/projects",
        expect.objectContaining({ name: "新專案" }),
        { headers: { "X-Team-Id": "t2" } },
      ),
    );
  });

  it("重新開啟時查詢失敗，不沿用上次團隊（不送出殘留 teamId）", async () => {
    mockTeams(
      [{ id: "t1", name: "核心團隊" }],
      [{ teamId: "t1", codes: ["project.create"] }],
    );
    const { qc, setOpen } = renderDialog();
    await waitForEligible();

    setOpen(false);
    qc.removeQueries({ queryKey: ["teams-create-perm"] });
    vi.mocked(api.get).mockRejectedValue(new Error("Network Error"));
    setOpen(true);
    await waitFor(() => expect(api.get).toHaveBeenCalledWith("/teams"));
    await act(async () => {});

    fillNameAndSubmit();
    await waitFor(() => expect(toast.error).toHaveBeenCalledWith("請選擇所屬團隊"));
    expect(api.post).not.toHaveBeenCalled();
  });
});
