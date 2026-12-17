import { describe, it, expect, vi, beforeEach } from "vitest";
import { act, render, screen } from "@testing-library/react";
import { toast } from "sonner";
import { ConnectionBanner } from "./ConnectionBanner";
import { HubConnectionState } from "@microsoft/signalr";
import { usePresenceStore } from "@/lib/collaboration";
import { useAuth } from "@/stores/auth";

vi.mock("sonner", () => ({
  toast: { success: vi.fn(), error: vi.fn() },
}));

vi.mock("@/lib/collaboration", async () => {
  const actual = await vi.importActual<typeof import("@/lib/collaboration")>("@/lib/collaboration");
  return {
    ...actual,
    getCollaborationHub: vi.fn().mockResolvedValue({}),
  };
});

const setUser = (authenticated: boolean) =>
  useAuth.setState({
    user: authenticated
      ? { userId: "u1", username: "alice", displayName: "Alice", isAdmin: false }
      : null,
  });

describe("ConnectionBanner", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
  });

  it("renders nothing when user is not authenticated", () => {
    useAuth.setState({ user: null });
    const { container } = render(<ConnectionBanner />);
    expect(container.firstChild).toBeNull();
  });

  it("renders nothing when connected and no recent reconnection", () => {
    useAuth.setState({
      user: { userId: "u1", username: "alice", displayName: "Alice", isAdmin: false },
    });
    usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
    const { container } = render(<ConnectionBanner />);
    expect(container.firstChild).toBeNull();
  });

  it("renders reconnecting alert when connection is lost", () => {
    useAuth.setState({
      user: { userId: "u1", username: "alice", displayName: "Alice", isAdmin: false },
    });
    usePresenceStore.getState().setConnectionState(HubConnectionState.Reconnecting);
    render(<ConnectionBanner />);
    expect(screen.getByText(/正在嘗試自動重新連線/)).toBeInTheDocument();
  });

  it("renders disconnected warning with retry button when disconnected", () => {
    useAuth.setState({
      user: { userId: "u1", username: "alice", displayName: "Alice", isAdmin: false },
    });
    usePresenceStore.getState().setConnectionState(HubConnectionState.Disconnected);
    render(<ConnectionBanner />);
    expect(screen.getByText(/即時同步連線已離線/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /重試連線/ })).toBeInTheDocument();
  });

  it("已登入時從重新連線狀態恢復會以 toast 通知，且不在版面內渲染綠色橫幅", () => {
    setUser(true);
    const { container } = render(<ConnectionBanner />);
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Reconnecting);
    });
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
    });

    expect(toast.success).toHaveBeenCalledTimes(1);
    expect(toast.success).toHaveBeenCalledWith("即時連線已恢復，最新資料已自動同步！");
    expect(container.firstChild).toBeNull();
    expect(screen.queryByText(/即時連線已恢復/)).not.toBeInTheDocument();
  });

  it("已登入時從離線狀態恢復也會以 toast 通知", () => {
    setUser(true);
    usePresenceStore.getState().setConnectionState(HubConnectionState.Disconnected);
    render(<ConnectionBanner />);
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
    });

    expect(toast.success).toHaveBeenCalledTimes(1);
    expect(toast.success).toHaveBeenCalledWith("即時連線已恢復，最新資料已自動同步！");
  });

  it("首次連上（Connecting→Connected）不彈恢復 toast", () => {
    setUser(true);
    usePresenceStore.getState().setConnectionState(HubConnectionState.Connecting);
    render(<ConnectionBanner />);
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
    });
    expect(toast.success).not.toHaveBeenCalled();
  });

  it("未登入時從斷線恢復不彈 toast", () => {
    setUser(false);
    render(<ConnectionBanner />);
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Disconnected);
    });
    act(() => {
      usePresenceStore.getState().setConnectionState(HubConnectionState.Connected);
    });
    expect(toast.success).not.toHaveBeenCalled();
  });
});
