[English](CHANGELOG.md) · **繁體中文**
# 變更記錄

Entask 所有值得注意的變更都記錄在本檔。

格式以 [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) 為基礎，
且本專案遵循[語意化版本](https://semver.org/spec/v2.0.0.html)。

## [1.0.20] - 2026-12-17

### 變更

- 更新執行期依賴 `Microsoft.Bcl.Cryptography` 至 11.0.1、測試工具 `Microsoft.NET.Test.Sdk` 至 18.13.0。

## [1.0.19] - 2026-12-17

### 變更

- 更新 web 依賴（npm minor/patch 群組 27 包）：React 與 React DOM 19.3.1、Radix UI 元件、TanStack Query 5.108.7、axios 1.22.0、lucide-react 1.91.0、recharts 3.11.3、zustand 5.1.0、oxlint 1.97.0、@formatjs/intl-localematcher 0.10.4 等。

## [1.0.18] - 2026-12-17

### 安全性

- 開發伺服器依賴 `vite` 更新至 8.4.4，修補 CVE-2026-140097（8.3.0 至 8.3.6 在 Vite 開發伺服器暴露於網路時受影響）。

### 修正

- 專案報表：尚無已審查卡片時，審查通過率改顯示「—」，不再顯示 100%。
- 建立專案對話框：團隊選單預選目前團隊（或使用者唯一可建立專案的團隊），不覆寫手動選擇，重新開啟時重設。
- 團隊角色：角色列表的權限碼改以在地化名稱顯示（原始碼保留在 tooltip）。
- 連線橫幅：已登入使用者恢復連線時改以 toast 顯示，不再出現綠色的恢復 flow 橫幅；重新連線與中斷連線的橫幅不變。
- 登入頁：右上角新增語言選單（跟隨瀏覽器／六語系）。
- 專案卡片：空或純空白的描述不再渲染占位文字。
- 卡片對話框：刪除按鈕與其確認動作改靠右分組，與封存／複製在視覺上分開。

## [1.0.17] - 2026-12-16

### 安全性

- `POST /api/auth/login` 與 `PUT /api/teams/{teamId}/members` 缺少 `username` 或傳入 `null`、`POST /api/auth/refresh` 缺少 `refreshToken` 或傳入 `null`、`PUT /api/me/password` 缺少 `currentPassword` 或傳入 `null` 時，改回既有的正常 `401`／`400` 回應，不再回 `500`。
- `POST /api/auth/users` 缺少 `password` 或傳入 `null` 時，改回正常的 `400` 密碼驗證錯誤，不再回 `500`。
- 同一帳號（username 正規化後）的登入嘗試以 per-process 序列化，單一實例上的併發錯誤密碼突刺在帳號鎖定生效前最多只會做五次密碼驗證。
- `GET /api/me/work` 的指派卡片與待審清單套用與 `GET /api/projects` 相同的專案可見性規則，失去專案存取權的既有指派不再洩漏卡片、專案、看板或列表名稱。
- 專案與團隊權限檢查（包含 `GET /api/teams/my-permissions` 與使用者績效報表的團隊範圍）忽略角色屬於其他團隊的團隊成員列。

### 修正

- `PUT /api/me/password` 等待另一請求的序列化租約時，會隨連線中止而停止等待。

### 備註

- 啟動 migration `RemoveOrphanCardAssignments` 會清理僅靠既有跨團隊專案成員列成立（或以其他方式已無有效專案存取權）的孤立卡片指派：刪除受影響的 `CardMembers` 列，保留仍具有效專案成員資格、在專案團隊有 `project.*`／`board.*`／`card.*` 權限角色、或具 admin claim（含改名前的 `taskify:admin` claim）的使用者；`CardReviews` 只軟刪現任 `pending` 列（設 `RemovedAt`），保留 approved／rejected 的審查歷史。Migration 在啟動時自動執行，沒有手動步驟；唯讀盤點 SQL（含這支 migration 不刪除的既有跨團隊團隊成員列）見 `docs/SELF-HOSTING.md` 第 6 節。
- 登入的 per-account 序列化是 per-process：鎖在行程記憶體，每個實例各自序列化，N 個副本對同一帳號在鎖定生效前仍最多可做 N × 5 次密碼驗證。

## [1.0.16] - 2026-12-16

### 安全性

- 登入請求缺少 `password` 或傳入 `null` 時，無論帳號是否存在都回相同的 `401` 回應，不再對存在的帳號回 `500`。
- 同一使用者的 `PUT /api/me/password` 併發請求以 per-process 方式序列化，單一實例內限流窗中最多只會進行五次現行密碼的失敗驗證。
- 既有的跨團隊專案成員列不再被專案可見性、成員數與名冊、卡片成員與審查者檢查、複製、工作日誌專案範圍採計，並由升級 migration 刪除。

### 變更

- 更新執行期依賴至 `Npgsql.EntityFrameworkCore.PostgreSQL` 10.0.4 與 `Swashbuckle.AspNetCore` 10.3.1；CI Actions 更新至 `actions/checkout` v7.0.1、`actions/setup-dotnet` v6.1.0、`actions/setup-node` v7.2.0，公開流程另更新 `gitleaks/gitleaks-action` v3.0.0；測試工具更新至 `coverlet.collector` 10.1.1、`Microsoft.AspNetCore.SignalR.Client` 10.0.16、`Microsoft.NET.Test.Sdk` 17.14.2、`xunit.runner.visualstudio` 3.1.5。

### 備註

- 升級時會刪除既有的跨團隊專案角色列（專案成員綁定其他團隊的自訂角色）。程式碼已不再接受或採計這些綁定，啟動時的 migration 會把它們刪除，避免繼續讓專案可見或被指派卡片。

## [1.0.15] - 2026-12-14

### 安全性

- 複製卡片、列表、看板或專案時，**來源**專案現在要求 `project.edit`，只有讀取權不夠。目標端的檢查不變（`card.create`、`board.edit`、`board.create`、目標團隊的 `project.create`）。使用者不能編輯來源專案時，卡片、看板與列表的複製按鈕不會顯示。
- 跨團隊的專案複製不再搬移專案成員。複製到另一個團隊的新專案從沒有成員開始；同團隊複製保留成員與角色。
- 指派團隊成員、建立或修改團隊角色、指派專案成員時，授予的角色必須是授予者自己有效權限的子集。管理員豁免。
- 專案角色只接受全域系統樣板，或專案所屬團隊的自訂角色。跨團隊的角色綁定不再貢獻任何權限，作為縱深防禦。
- 頭像上傳的**單檔**上限仍是 5 MiB；multipart 請求 body 的上限是 6 MiB（5 MiB 檔案上限 ＋ 1 MiB 的 boundary 與欄位標頭空間），所以 5 MiB 的檔案上限不再被全域 1 MiB 請求上限截掉。
- 每使用者在 15 分鐘內現行密碼失敗 5 次後，後續的修改密碼請求會回 `429` 並帶 `Retry-After`；修改成功會歸零。
- 帳號不存在、鎖定與停用的登入嘗試會以 dummy hash 驗證，付出與密碼錯誤相同的密碼雜湊成本（same password-hash cost）。

### 修正

- 權限不足的回應在各端點使用同一個共用的錯誤 body 形狀。

### 變更

- 內附的 Caddy 映像釘在 `2.11-alpine`；CI 的 GitHub Actions 釘在 commit SHA；Dependabot 涵蓋 Docker Compose stack。

### 備註

- API 契約變更：複製卡片、列表、看板或專案時，來源專案要求 `project.edit`；跨團隊的專案複製不再搬移成員；角色授予必須是授予者有效權限的子集（管理員豁免）；專案角色只接受全域系統樣板或專案所屬團隊的自訂角色，跨團隊角色綁定不再授予權限；`PUT /api/me/password` 在 15 分鐘內現行密碼失敗 5 次後，後續請求回 `429` 並帶 `Retry-After`。
- 修改密碼失敗限流是 per-process：計數存在行程記憶體，重啟即歸零；每個實例各自計數，N 個副本時每使用者每 15 分鐘窗最多可有 N × 5 次現行密碼失敗嘗試。

## [1.0.14] - 2026-12-13

### 修正

- 公開庫沒有私有匯出管線（`tools/public-export/`）時，`check:ignore-safety` CI 檢查不再失敗：它會印出提示並跳過那一層，仍照驗 `.gitignore` 與 `.dockerignore`；若檔案已被 git 追蹤但工作樹缺檔，仍然失敗。這修掉 v1.0.13 的 CI 紅燈。

### 備註

- 除這項 CI 檢查外，v1.0.13 與本版功能相同。

## [1.0.13] - 2026-12-13

### 安全性

- 內附的 compose stack 只把應用程式埠發佈在 `127.0.0.1`。要對外開放時才設 `APP_BIND_IP=0.0.0.0`。
- 選用的 TLS override 會在 app 前面跑 Caddy：`docker-compose.tls.yml` 對公開網域自動簽發 HTTPS，`docker-compose.tls-internal.yml` 在區網使用 Caddy 的本機 CA。兩者都把應用程式埠強制改回 loopback，並讓 Caddy 成為唯一被信任的轉送標頭對端；`X-Forwarded-For` 與 `X-Forwarded-Proto` 在邊緣被覆寫，而不是附加。
- 內網 CA 模式會移除 HSTS，避免不受信任的憑證把主機釘住、讓瀏覽器再也進不了站台。
- 公開 CI 流程新增每週排程，依賴漏洞公告不必等下一次 push 才會被掃到。Dependabot 版本更新已為 NuGet、npm 與 GitHub Actions 設定。

### 變更

- 應用程式埠改為只綁 loopback。若你的部署是從其他機器直接連純 HTTP 埠，升級後要設 `APP_BIND_IP=0.0.0.0`，或改用其中一個 TLS override；見 `docs/SELF-HOSTING.md`。

### 修正

- `ENTASK_HOST` 是 IP 位址時，內網 TLS 模式可以正常連線。瀏覽器連 IP 字面值不送 SNI，Caddy 因此選不到憑證而關閉握手；內附的 Caddyfile 現在把 `default_sni` 設為 `ENTASK_HOST`。
- Windows 容器建置不再排除 `src/*/Storage/` 底下的 C# 原始碼；Docker Desktop 的 `.dockerignore` 比對不分大小寫，曾讓 v1.0.12 的映像建置失敗。
- CI 會檢查 `.gitignore`、`.dockerignore` 與公開匯出的 excludes 沒有排除 `src/` 底下任何 tracked C# 檔。

### 備註

- 自架文件補記：Docker Desktop（Windows／macOS）會改寫發佈埠的來源位址，per-IP 限流看到的是同一個 gateway 位址；改掉 `TLS_HTTPS_PORT` 時要直接開 HTTPS 埠。

## [1.0.12] - 2026-12-13

### 安全性

- `POST /api/auth/logout` 與 SignalR hub（`/hubs/collaboration`，含 `/negotiate`）改為 per-IP 限流，且與 login／refresh 各自使用獨立的桶。預設穩態為每分鐘 120 次 logout、600 次 hub 請求；閒置過的桶在第一分鐘最多可送兩倍。hub 的限流只涵蓋已認證請求，因為授權在限流之前執行。
- 成員指派端點對「未知使用者」、「已停用使用者」與「角色無效」回傳同一個泛用錯誤。請求形狀驗證（缺少角色清單、無效時區）移到目標查詢之前，回應因此不再隨帳號是否存在而變化。
- 附件與頭像上傳會依宣告的 Content-Type 檢查檔頭（PNG、JPEG、GIF、WebP、PDF、ZIP／OOXML、OLE2）。純文字與 CSV 沒有可靠的簽章，維持豁免。
- 報表匯出路徑（CSV／JSON 與 Excel）要求 `from` 與 `to` 同時提供或同時省略；單邊界匯出會繞過 366 天護欄，因此拒絕。JSON 報表與 drill-down 路由維持單邊界。
- `POST /api/auth/logout` 帶 null refresh token 時回 `204`，不再是 `500`。
- `RefreshTokens.TokenHash` 新增非唯一索引（logout 的等值查詢使用）。

### 備註

- `AuthRateLimit__LogoutPermitLimit` 與 `AuthRateLimit__SignalRPermitLimit` 可調整兩個新桶。
- 一個資料庫遷移新增上述索引，啟動時執行。

## [1.0.11] - 2026-12-12

### 安全性

- 公開 repo 的 CI 現在會執行 NuGet 與 npm 執行期依賴的弱點掃描。1.0.10 的說明描述的是私有來源庫的 workflow；本版讓公開 workflow 與之一致。

### 備註

- 僅文件與 CI；沒有執行期程式碼、資料庫遷移或設定變更。
- 自架文件補上 `TrustAllProxies=true` 與 auth 限流分區的說明，以及小部署的 login／refresh 建議值。
- `docker-compose.yml` 註明內附的 stack 只提供 HTTP，前面必須有 TLS 終結代理。

## [1.0.10] - 2026-12-12

### 安全性

- 收斂 `GET /api/users/{userId}/performance`：主管現在只看得到「呼叫者所管理團隊」的卡片。先前只要有一個共同管理團隊，就會聚合目標在所有團隊的卡片，包含呼叫者未管理的團隊。本人與管理員的視角不變。
- 為 `POST /api/auth/login` 與 `POST /api/auth/refresh` 加上 per-IP 限流。預設每個 IP 每分鐘 120 次 login、600 次 refresh（穩態；第一分鐘上限分別為 240／1200）。被拒絕的請求回 `429` 並帶 `Retry-After`。前端在 refresh 被限流時保留 session，登入頁顯示限流訊息。預設值按「公司共用出口 IP」的規模設計；出口更大的部署可用 `AuthRateLimit__LoginPermitLimit`／`AuthRateLimit__RefreshPermitLimit` 調整。per-account lockout（連續 5 次失敗鎖 15 分鐘）仍是猜密碼的主要防線。

### 備註

- CI 在後端與前端 job 掃描 NuGet 與 npm 執行期依賴的已知漏洞。（1.0.11 更正：這句描述的是私有來源庫的 workflow；公開 workflow 自 1.0.11 起才有這些掃描。）
- 沒有資料庫 migration。若 Entask 跑在反向代理後面，請設定 `ForwardedHeaders`，login／refresh 限流才會按客戶端 IP 計算；未設定時所有客戶端會共用代理的桶。隨附的 `fly.toml` 已讀取 `Fly-Client-Ip`。

## [1.0.9] - 2026-12-11

### 安全性

- 將 .NET 10 的 Microsoft 套件升到 10.0.16，修正 ASP.NET Core Identity（`Microsoft.AspNetCore.Identity.EntityFrameworkCore`、`Microsoft.Extensions.Identity.Core`）的 medium 等級公告，以及 `Microsoft.Bcl.Cryptography` 的 high 等級公告。後者原本經由 JWT bearer 的 IdentityModel 依賴被固定在 10.0.2，現在直接引用修補版。
- 一併將 `Microsoft.EntityFrameworkCore.Design`、`Microsoft.AspNetCore.Authentication.JwtBearer`、`Microsoft.AspNetCore.Mvc.Testing` 升到 10.0.16，讓套件圖停在同一修補層級。

### 備註

- 沒有資料庫 migration 或設定變更。

## [1.0.8] - 2026-12-11

### 安全性

- 將 `react-router-dom` 升到 7.18.7，修正 `matchPath`／`matchRoutes` 的 high 等級 ReDoS、`redirect()` 的開放轉址、Origin 驗證的跨 scheme CSRF 繞過，以及 meta refresh 屬性的 XSS。
- 將 `ws` 升到 7.5.15，修正 high 等級的記憶體耗盡 DoS。該套件只由 SignalR 用戶端在 Node.js 環境使用；瀏覽器端走原生 WebSocket。
- 更新 `i18next-parser` 建置檢查使用的 dev-only 間接依賴 `glob`（14.0.9）與 `minimatch`（11.0.12）。
- 其餘 dev-only 的 `i18next` 公告（`i18next-parser` 下的巢狀 copy，父層支援範圍內沒有修正版）不影響正式執行環境。

### 備註

- 沒有資料庫 migration 或設定變更。

## [1.0.7] - 2026-11-09

### 安全性

- 修正 Web 端的跨帳號資料外洩：登出、切換帳號，或從其他分頁登入時，現在會清除共用的查詢快取、停止前一個帳號的即時協作連線、關閉其通知，並由共用儲存還原新的 session。
- 修正停用與刪除的使用者仍可用已簽發的 access token 存取 API（最長 30 分鐘）的問題。每個已驗證請求（含 SignalR negotiate）現在都會檢查帳號狀態，回 401 `auth.sessionInvalid`。
- 修正撤權後 SignalR 訂閱仍然有效的問題：停用或刪除使用者、移除團隊／專案成員、變更角色時，現在會立即中止該使用者的既有連線並讓權限快取失效；重連時重新驗證目前權限。
- 修正 `localStorage` 不可用（隱私模式或配額已滿）時無法登入的問題。請求與 token refresh 改用記憶體 session；跨分頁的 token 輪替透過 `storage` 事件同步，session 被替換時會丟棄在途 refresh，避免 refresh token 重放導致所有 session 被撤銷。
- 強化 refresh 的持久化：一個帳號的 token 不可能被寫進另一個帳號的儲存記錄；登入寫入失敗也不會讓前一個帳號復活。

### 備註

- 沒有資料庫 migration 或設定變更。

## [1.0.6] - 2026-11-03

### 安全性

- JWT 簽章金鑰改為啟動時驗證：`Jwt:Secret` 必須至少 32 個 UTF-8 位元組；空值或過短會讓 host 啟動失敗，不再拖到登入時才壞。
- 附件上傳全面套用文件上的 20 MiB 上限：multipart 請求 body 上限 21 MiB（20 MiB 檔案＋1 MiB boundary／標頭），並加 `Content-Length` 前置檢查。先前的有效上限接近 128 MiB。
- 附件下載與建立使用者端點現在會在任何 admin／權限判斷前拒絕停用或刪除的主體，回 401 `auth.sessionInvalid`。
- `follow-redirects` 升到 1.16.2，修掉 1.16.0–1.16.1 的 high 等級公告。

### 備註

- 停用管理員會撤銷該使用者的 refresh token，但已簽發的 access token 在到期前仍有效（最長 30 分鐘）。若懷疑 access token 外洩，請輪替 `Jwt:Secret`。
- 沒有資料庫 migration。升級注意：`Jwt:Secret` 必須至少 32 個 UTF-8 位元組；超過 20 MiB 的附件現在會被拒絕。

## [1.0.5] - 2026-10-21

### 修正

- 安全性：建置與測試用的相依套件 `vite` 升到 8.3.5（內含的 `launch-editor` 三個 high 等級
  公告已修：Windows 參數轉義與存在性檢查繞過）；正式相依鏈中的 `follow-redirects` 升到
  1.16.1（兩個 high：認證標頭可能跨來源外洩）。
- 手機版：成員績效檔案（考核表）改為在視窗內垂直捲動，不再超出畫面下緣。
- 手機版：團隊報表 drill-down 表格的卡片欄保持可讀；窄螢幕改由表格橫向捲動，
  不再一列一個字。

### 備註

- 沒有資料庫 migration，也沒有設定變更。

## [1.0.4] - 2026-10-21

### 修正

- 前端測試套件不再假設團隊報表 drill-down 斷言裡「日期」與「時段」之間是哪一個空白字元；
  ICU 版本在該處不同（U+2009 與 U+0020），1.0.3 的 CI 因此失敗。使用者可見行為不變。

## [1.0.3] - 2026-10-21

### 新增

- 團隊績效報表可解釋性：每位成員的評級附上分解——完成率對到的等級、準時交付率與
  一次交付通過率的 S 門檻（含門檻值與樣本數），以及主管評分調整（含所依據的平均分）。
- 成員的完成率、準時交付率、一次交付通過率與平均評分可 drill-down 到背後的卡片或
  review 明細；沒有權限閱讀的列會單獨計數，不會默默消失。
- 截止日變更會記錄舊值與新值，並顯示在準時交付率的明細裡。歷史從本版開始；
  本版之前的變更沒有舊值可追。

### 修正

- 團隊報表改用完整內容寬度、成員操作入口移到第一欄，可點的數字有可見的提示。
- 使用者管理與系統活動頁改用與其他頁面相同的頁殼。
- 列印成員考核表只輸出一頁：對話框不再於每一頁重複，應用程式外殼、關閉鈕與頭像不進紙張。

### 備註

- 沒有資料庫 migration，也沒有設定變更。

## [1.0.2] - 2026-10-16

### 修正

- 安全性：隨前端出貨的 HTTP 客戶端 `axios` 升至 1.20.0，解掉正式相依樹上的 12 條通報
  （其中 7 條 high）；僅供建置與測試使用的 `undici`、`vitest`、`brace-expansion`、
  `source-map-js` 也升到已修正的版本。
- CI 工作流程改為明示最小權限 `permissions`（`contents: read`），解掉三條 code scanning 通報。
  使用者可見行為不變。

## [1.0.1] - 2026-10-16

### 修正

- 前端測試套件不再假設繁體中文日期時間輸出裡「日期」與「時段」之間是哪一個空白字元；
  ICU 版本在該處不同（U+2009 與 U+0020），1.0.0 的 CI 因此失敗。使用者可見行為不變。

## [1.0.0] - 2026-10-16

首次開源發行，以 GNU Affero General Public License version 3.0 only
（AGPL-3.0-only）授權。

### 新增

- 看板：拖放、清單／卡片排序，以及各專案成員；觸控裝置上長按即開始拖曳，清單握把則立即拖曳
- 每個專案的心智圖檢視
- 卡片工作日誌（估計 vs. 實際工時）、個人工作日誌頁與團隊工作日誌
- 專案報表：狀態、工作量、評等，以及可選時間範圍的工作日誌報表
- 日曆與甘特圖檢視，以及可批次編輯的表格檢視
- 卡片審查生命週期：請求審查、核准、要求變更、移除審查者；送出審查前另有確認步驟
- 自訂欄位、標籤、檢查清單、留言、附件、全域搜尋與通知
- 以角色為基礎的存取控制，權限可細分到專案
- 僅限管理員的系統活動記錄，涵蓋使用者生命週期事件；重設密碼時一併解鎖帳號
- 卡片活動、留言與系統活動記錄皆為 cursor 分頁（「載入更多」）
- 強化的部署預設值：容器以非 root 使用者執行、健康檢查、安全標頭與內容安全政策，以及反向代理轉送標頭支援
- 六種語系，包含英文與繁體中文
- 以 Docker Compose 一鍵自架；附 Fly.io 部署檔
- 登入頁與使用者選單中的 AGPL 第 13 條原始碼提供連結

[1.0.9]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.9
[1.0.8]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.8
[1.0.7]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.7
[1.0.6]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.6
[1.0.5]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.5
[1.0.4]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.4
[1.0.3]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.3
[1.0.2]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.2
[1.0.1]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.1
[1.0.0]: https://github.com/ZebroDev/Entask/releases/tag/v1.0.0
