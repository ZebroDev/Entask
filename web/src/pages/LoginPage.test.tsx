import { describe, it, expect, vi, beforeEach, afterEach } from "vitest";
import { act, render, screen, fireEvent, waitFor } from "@testing-library/react";
import { MemoryRouter } from "react-router-dom";
import { toast } from "sonner";
import { LoginPage } from "./LoginPage";
import { useAuth } from "@/stores/auth";
import i18n, { setLocale } from "@/i18n";
import { LOCALE_STORAGE_KEY } from "@/lib/storage-keys";

vi.mock("sonner", () => ({ toast: { error: vi.fn() } }));

function renderLogin() {
  return render(
    <MemoryRouter>
      <LoginPage />
    </MemoryRouter>
  );
}

function submitLogin() {
  fireEvent.change(screen.getByLabelText("帳號"), { target: { value: "admin" } });
  fireEvent.change(screen.getByLabelText("密碼"), { target: { value: "x" } });
  fireEvent.click(screen.getByRole("button", { name: "登入系統" }));
}

beforeEach(() => {
  // 真 store 的 login 會打網路；本檔只驗表單，不送出。
  useAuth.setState({ login: vi.fn() });
  vi.clearAllMocks();
});

afterEach(async () => {
  // 語系以外的 env 由本檔自己收乾淨；locale 也在這裡還原（含 localStorage 鍵），
  // 不讓某一支測試切過語系後，後面的測試靠 setup.ts 的下一輪 beforeEach 才救回來。
  vi.unstubAllEnvs();
  await act(async () => {
    await setLocale(null);
  });
});

describe("LoginPage 展示帳號填入", () => {
  it("開發環境：填入鈕存在，點擊後帶入 dev 種子帳密", () => {
    renderLogin();

    fireEvent.click(screen.getByRole("button", { name: "填入預設管理員帳號 (Admin)" }));

    expect(screen.getByLabelText("帳號")).toHaveValue("admin");
    expect(screen.getByLabelText("密碼")).toHaveValue("Entask@Dev2026");
  });

  it("production 建置：填入鈕與其提示都不渲染，dev 帳密不進 bundle", () => {
    // 注意：vitest 的 `_envBooleans` 會把布林轉成字串（`env[name] = value ? "1" : ""`，
    // vitest/dist/chunks/test.*.js），所以這裡存進去的是 `""` 而不是 `false`。
    // 兩者在 `&&` 之下等價、本測試有效；但若把閘門改成 `=== false` 之類的嚴格比較，
    // 測試環境與 production（真的 false）就會分岔。
    vi.stubEnv("DEV", false);

    renderLogin();

    // 兩者必須一起消失：只留提示會是半句話（「快速體驗 / 開發者預設帳號」配一顆不存在的鈕）。
    expect(screen.queryByRole("button", { name: "填入預設管理員帳號 (Admin)" })).toBeNull();
    expect(screen.queryByText("快速體驗 / 開發者預設帳號")).toBeNull();
    // 對照組：表單本體不受閘門影響。
    expect(screen.getByRole("button", { name: "登入系統" })).toBeInTheDocument();
  });
});

describe("LoginPage 的錯誤訊息", () => {
  // H1（2026-12-12）：429 是限流、不是帳密錯誤。顯示成「請檢查帳號密碼」會讓使用者
  // 反覆重試，把同一個 IP 的 login 桶維持在空的。
  it("login 回 429 時顯示速率限制訊息", async () => {
    useAuth.setState({
      login: vi.fn().mockRejectedValue({
        name: "AxiosError",
        message: "Request failed with status code 429",
        isAxiosError: true,
        response: { status: 429 },
      }),
    });
    renderLogin();

    submitLogin();

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith("請求過於頻繁，請稍後再試")
    );
  });

  // 反向對照：401 仍走登入頁刻意的泛用訊息（不分「帳號不存在」與「密碼錯誤」）。
  it("login 回 401 時仍顯示泛用的帳密錯誤訊息", async () => {
    useAuth.setState({
      login: vi.fn().mockRejectedValue({
        name: "AxiosError",
        message: "Request failed with status code 401",
        isAxiosError: true,
        response: { status: 401 },
      }),
    });
    renderLogin();

    submitLogin();

    await waitFor(() =>
      expect(toast.error).toHaveBeenCalledWith("登入失敗，請檢查帳號密碼")
    );
  });
});

describe("LoginPage 的語言切換", () => {
  it("登入頁即可切換語系，立即套用並寫入 localStorage", async () => {
    renderLogin();

    const select = screen.getByRole("combobox", { name: "介面語言" });
    expect(screen.getByRole("option", { name: "English" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "跟隨瀏覽器" })).toBeInTheDocument();

    fireEvent.change(select, { target: { value: "en" } });

    await waitFor(() => expect(i18n.resolvedLanguage).toBe("en"));
    expect(document.documentElement.lang).toBe("en");
    expect(localStorage.getItem(LOCALE_STORAGE_KEY)).toBe("en");
    // 畫面文案跟著切換（不是只改選單的 value）。
    expect(screen.getByRole("button", { name: "Sign in" })).toBeInTheDocument();
  });

  it("選回跟隨瀏覽器會刪除明確語系鍵（不是存 null 字串）", async () => {
    renderLogin();

    fireEvent.change(screen.getByRole("combobox"), { target: { value: "ja" } });
    await waitFor(() => expect(localStorage.getItem(LOCALE_STORAGE_KEY)).toBe("ja"));

    fireEvent.change(screen.getByRole("combobox"), { target: { value: "" } });

    await waitFor(() => expect(localStorage.getItem(LOCALE_STORAGE_KEY)).toBeNull());
    expect(localStorage.getItem(LOCALE_STORAGE_KEY)).not.toBe("null");
    expect(i18n.resolvedLanguage).toBe("zh-TW");
  });

  it("dev 建置會認得已存的偽語系選擇（與設定頁相同）", () => {
    localStorage.setItem(LOCALE_STORAGE_KEY, "en-XA");
    renderLogin();

    const select = screen.getByRole("combobox") as HTMLSelectElement;
    expect(select.value).toBe("en-XA");
    expect(screen.getByRole("option", { name: "Pseudo (en-XA)" })).toBeInTheDocument();
  });
});

describe("LoginPage 的 Source offer（AGPL-3.0 §13）", () => {
  it("頁腳提供一條指向對應原始碼的連結", () => {
    renderLogin();

    const link = screen.getByRole("link", { name: "原始碼 (AGPL-3.0)" });

    // 預期值刻意寫死字面 URL，不 import `SOURCE_URL`：把常數 import 進來，常數本身
    // 寫錯時斷言會跟著一起錯、測試照樣綠——這一支要防的正是那個（改常數應該逼人
    // 做一次刻意的決定，而不是安靜地跟著改）。
    expect(link).toHaveAttribute("href", "https://github.com/ZebroDev/Entask");
    // `noreferrer` 不是防 reverse tabnabbing（現代瀏覽器對 target=_blank 已預設 noopener），
    // 是防把**自架實例的內部 URL** 從 Referer 標頭漏給 GitHub。
    expect(link).toHaveAttribute("target", "_blank");
    expect(link.getAttribute("rel")).toContain("noreferrer");
  });
});
