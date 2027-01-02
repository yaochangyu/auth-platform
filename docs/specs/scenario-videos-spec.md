# 完整使用場景操作影片規格書（Scenario Videos）

> **來源想法**：[GitHub Issue #230](https://github.com/yaochangyu/auth-platform/issues/230)
> **狀態**：已對齊（路線 B），準備拆單實作
> **詞彙規範**：嚴格遵循 [`GLOSSARY.md`](../../GLOSSARY.md)

---

## Problem Statement

Auth Platform 已具備完整的會員中心、授權中心（OAuth 2.1 / OIDC）、開發者後台、管理後台、OpenLDAP 員工目錄與 DemoHub 第三方示範站，但目前僅有文字規格書、靜態流程圖與快速回歸 E2E 測試：

1. 利害關係人、合作夥伴開發者與新進工程師無法透過直觀的端到端操作畫面，快速理解「會員註冊 → 開發者申請應用與資料欄位 → 管理員審核上架 → 第三方串接 SSO → 會員於授權同意頁確認並登入 → 跨站 Silent SSO 與收回授權」等完整跨角色旅程。
2. 既有的瀏覽器 E2E 測試套件以平行、無停頓、無畫面導引的方式執行，且未納入 DemoHub 第三方前台，失敗時才保留錄影，無法直接作為觀賞用操作影片。
3. 若由人工手動螢幕錄製，不僅耗時、難以在每次功能演進後重現，也容易因環境殘留資料而影響展示一致性。

---

## Solution

建立一套**零入侵產品程式碼、可一鍵重現、隔離執行**的自動化端到端場景錄影套件：

1. 在獨立的隔離錄影環境中，於既有平台服務之外疊加啟動 **DemoHub** 作為真實第三方應用程式載體，使影片能完整呈現跨站 OAuth 2.1 / OIDC 授權、逐欄授權同意（Consent）、UserInfo、OAuth Trace 與跨站 Silent SSO。
2. 建立獨立的 Playwright 錄影設定與 6 支端到端場景劇本（S1～S6），以單一主視窗依序切換角色、固定 `1280×720` 解析度、適度操作節奏與無侵入頁頂角色／步驟浮標，直接輸出 6 支連貫的 `.webm` 操作影片。
3. 錄影完成後自動產生一份零外部依賴的離線靜態 HTML 展示總覽頁，方便本機瀏覽、分享或透過手動觸發的 CI 工作流以 Artifact 形式交付，且影片二進位檔不進 Git 版控。

---

## User Stories

1. As a 平台導入評估者或專案利害關係人, I want to 觀看「會員註冊、資料管理與雙軌登入」（S1）的端到端操作影片, so that 我能直觀理解 Email 驗證啟用、Write-Once 生日保護與手機簡訊 OTP 登入的完整體驗。
2. As a 合作夥伴開發者, I want to 觀看「開發者申請應用、管理員審核上架與 DemoHub 第三方 SSO／授權同意全流程」（S2）的操作影片, so that 我能清楚掌握從建立應用專案、申請會員資料欄位、通過審核、設定 OAuth Client 與雙金鑰輪替，到串接第三方站台與體驗跨站 Silent SSO 的完整步驟。
3. As a 平台隱私與合規審查者, I want to 觀看「上線後欄位變更分流」（S3）的操作影片, so that 我能確認應用專案擴張必要欄位須重審、審核中不中斷既有會員登入、會員拒絕新必要欄位不影響既有授權，以及縮減欄位立即生效的行為。
4. As a 資安審查者, I want to 觀看「會員帳號安全」（S4）的操作影片, so that 我能驗證第二因子（TOTP／Email OTP）與復原碼、信任裝置、登入紀錄與裝置會話撤銷、忘記密碼重設觸發 Security Stamp 秒級踢出舊會話，以及密碼到期強制變更的實際操作。
5. As a 平台維運與管理員, I want to 觀看「管理員治理、緊急斷路、會員停權與稽核日誌」（S5）的操作影片, so that 我能了解退件修正重送、一鍵緊急斷路（應用停用）使第三方授權立即失效、會員停權連帶停用應用專案、稽核日誌查閱與超級管理員指派／撤銷管理員的作業流程。
6. As a 企業 IT 管理員, I want to 觀看「員工帳號（OpenLDAP）全生命週期」（S6）的操作影片, so that 我能掌握建立員工帳號（含作廢未驗證佔用 Email 與一次性臨時密碼）、首次登入強制改密碼、員工畫面限制、重設 LDAP 密碼與停權同步的操作方式。
7. As a 開發者或維護者, I want to 在全新隔離環境中以單一指令錄製全部 6 支場景影片或指定單一場景重錄, so that UI 或流程改動後無須人工錄屏即可快速更新展示影片。
8. As a 影片觀眾, I want to 在影片畫面頂端看到目前操作角色與步驟標題，並在關鍵結果畫面有短暫停留, so that 即使沒有配音或外掛字幕，也能一眼看懂跨角色切換與操作重點。
9. As a 影片觀眾, I want to 直接在瀏覽器打開離線靜態展示總覽頁檢視所有場景簡介、角色與內嵌影片播放器（並標示已錄製／尚未錄製狀態）, so that 不需啟動任何伺服器即可流暢瀏覽全部影片。
10. As a 維護者, I want to 確保錄影套件與既有 E2E 測試完全隔離、不修改任何前後端產品程式碼，且影片檔案不納入 Git 版控, so that 既有的測試速度、隔離防護與儲存庫體積不受影響。
11. As a 團隊成員, I want to 透過手動觸發的 GitHub Actions 工作流遠端產出並下載場景影片 Artifact, so that 本機環境不便啟動整套容器時仍可取得最新展示影片。

---

## Implementation Decisions

### 1. 隔離錄影環境與 DemoHub 整合

- **獨立編排覆寫層**：維持既有 E2E 隔離編排不變（不啟動 DemoHub），另新增錄影專用的 Docker Compose 覆寫檔，疊加於主編排與 E2E 隔離編排之上。
- **DemoHub 網路與回送規則相容**：
  - `developer-api` 對 Confidential Client 的 `http://` Redirect URI 強制要求回送位址（`localhost` 或 `127.0.0.1`）。
  - 錄影環境中的 DemoHub 對外綁定隔離埠 `127.0.0.1:${E2E_DEMO_HUB_PORT}`，而平台四大站台維持 `*.1111.com.tw`（經由 Playwright host resolver 映射至各自的隔離埠）。
  - 此設計同時滿足回送位址驗證規則，並讓 DemoHub 與 `.1111.com.tw` 主網域完全隔離 Cookie，真實展現跨站 OAuth / OIDC 與 Silent SSO。
  - 錄影覆寫檔同步為 `identity-api` 補齊 `demo-hub`、`demo-shop-a`、`demo-forum-b` 種子 Redirect URI（指向 `http://127.0.0.1:${E2E_DEMO_HUB_PORT}/...`）與對應密鑰。
- **隔離防護延伸**：
  - 錄影設定在載入時除了執行既有隔離檢查外，額外檢查 `E2E_DEMO_HUB_PORT`：必填、須為 `1～65535` 整數、不可為預設主 demo 埠（`8094`）、不可與既有 6 個 `E2E_*_PORT` 重複。
  - 單號隔離環境變數產生腳本一併輸出 `E2E_DEMO_HUB_PORT`（取用既有埠段中未占用的偏移位），讓既有工單環境設定習慣無縫支援錄影。

### 2. 錄影架構與觀賞體驗（零入侵產品程式碼）

- **獨立設定與劇本目錄**：建立獨立的 Playwright 錄影設定與場景劇本目錄，完全不改動既有回歸測試設定；複用既有 Page Object 與環境輔助工具（Mailpit、SMSpit、DB、LDAP helper），並新增 DemoHub Page Object 封裝第三方站台操作。
- **錄影品質與節奏**：
  - 固定視窗與影片解析度為 `1280×720`，單一 worker 順序執行、不重試、每場景逾時上限 `180` 秒。
  - 透過 `slowMo: 120` 提供一致且自然的互動節奏；僅於關鍵結果畫面（表單送出狀態變更、授權同意頁、OAuth Trace、緊急斷路、稽核日誌列）短暫停頓 `1200–2000ms` 供閱讀。
  - 不做逐字打字特效、不做游標特效、不另產 `.srt`/`.vtt` 外掛字幕檔。
- **無侵入頁頂角色／步驟浮標（Director HUD）**：
  - 由錄影導演模組透過 Playwright 頁面初始化腳本與動態注入方式，在畫面頂端渲染固定高度（`36px`、`pointer-events: none`、最高層級）的輕量浮標，顯示 `[場景編號｜角色徽章] 步驟 X/Y：簡短動詞片語`。
  - 角色徽章依角色區分底色（會員、開發者、管理員、超級管理員、員工），並在頁面跳轉後自動維持目前角色與步驟文字。
  - 嚴格禁止修改各前後端產品應用程式原始碼以配合浮標或錄影。

### 3. 跨角色單一主鏡頭策略

- 每個場景劇本只對**單一主視窗（單一 `Page`）**開啟錄影，直接輸出單一支連貫的 `.webm`（VP8，1280×720），不引入 `ffmpeg` 或任何外部轉檔／拼接工具。
- 切換角色時，由導演模組清除當前瀏覽器 Cookie 與站台儲存狀態（或視劇本實際點擊登出按鈕），更新頁頂角色徽章並短暫停頓後導向下一角色入口。
- 鏡頭外的前置準備（如建立測試用開發者／管理員／會員帳號、調整密碼到期時間戳）與背景多裝置驗證（如 S4 驗證 Security Stamp 秒級踢出舊裝置會話）一律使用**不開啟錄影**的輔助 `BrowserContext` 或既有的後端輔助工具，確保主鏡頭焦點集中且每支影片長度落在約 1～2.5 分鐘。
- 劇本結束時由共用 fixture 將錄製完成的 `.webm` 以固定檔名存檔至輸出目錄（覆蓋舊檔），避免遺留在 Playwright 隨機雜湊子目錄。

### 4. 第一階段 6 支場景規格（S1～S6）

所有標題、浮標與展示文字嚴格遵守 `GLOSSARY.md`：

| 編號 | 輸出檔名 | 涵蓋角色 | 鏡頭內核心操作與驗證重點 |
|---|---|---|---|
| **S1** | `01-member-lifecycle.webm` | 會員 | Email 註冊 → 開啟 Mailpit 檢視驗證信並完成啟用（設密碼、暱稱）→ 登入會員中心 → 補填個人資料（展示 Write-Once 生日設定後鎖定）→ 綁定手機並於 SMSpit 取得 6 碼 OTP 驗證 → 登出後改以手機號碼雙軌登入 |
| **S2** | `02-developer-admin-sso-consent.webm` | 開發者 → 管理員 → 開發者 → 會員 | **（#230 主線）** 開發者登入開發者後台 → 建立應用專案並申請會員資料欄位（必要：暱稱；選填：Email、學歷、手機＋各自使用目的）→ 管理員登入管理後台檢視欄位用途並核准上架（`Active`）→ 開發者設定 Confidential OAuth Client（Redirect URI 指向 DemoHub）並發行 Client Secret（示範雙金鑰平滑輪替）→ 於 DemoHub 建立並串接該第三方站台 → 會員於 DemoHub 點擊 SSO 登入、於授權同意（Consent）畫面檢視目的並取消部分選填欄位、登入成功檢視 UserInfo 與 OAuth Trace → 切換至 DemoHub 第二站（`forum-b`）體驗跨站 Silent SSO → 回會員中心「已連結的應用程式」個別收回選填欄位並解除連結 |
| **S3** | `03-field-change-routing.webm` | 開發者 → 會員 → 管理員 → 會員 → 開發者 | 已上線應用由開發者新增必要欄位（生日）送重審 → 審核中既有會員於 DemoHub 執行 Silent SSO 仍照原設定通過 → 管理員核准欄位變更 → 會員再次登入觸發重新授權同意（先示範拒絕不影響既有授權，再示範同意取得新欄位）→ 開發者移除選填欄位立即生效不需重審 |
| **S4** | `04-member-security-and-sessions.webm` | 會員 | 登入會員中心啟用第二因子（TOTP／Email OTP）並檢視復原碼 → 登出後重新登入通過 2FA（勾選信任裝置）→ 檢視登入紀錄與裝置會話、執行撤銷裝置或登出所有裝置 → 執行忘記密碼透過 Mailpit 完成重設（背景輔助 context 驗證 Security Stamp 秒級踢出舊會話為 401，主鏡頭浮標呈現驗證結果）→ 觸發密碼到期強制變更（`password-expired`）完成更新 |
| **S5** | `05-admin-governance-circuit-breaker.webm` | 開發者 → 管理員 → 開發者 → 管理員 → 會員 → 超級管理員 | 開發者送出應用申請 → 管理員退件並填寫原因 → 開發者修正後重送（`resubmit`）→ 管理員核准上線 → 管理員觸發一鍵緊急斷路（應用狀態轉為「停用」`Suspended`）→ 驗證 DemoHub 既有授權與新登入立即失效 → 管理員執行會員停權（連帶停用其應用專案）與復權 → 查閱不可篡改稽核日誌（Audit Log）→ 超級管理員示範指派／撤銷管理員 |
| **S6** | `06-employee-openldap-lifecycle.webm` | 超級管理員 → 員工 → 管理員 | 超級管理員於管理後台建立員工帳號（含作廢未驗證佔用 Email、取得一次性臨時密碼）→ 員工以臨時密碼首次登入並強制變更密碼 → 驗證員工畫面限制（不可自行修改 Email、無社群登入入口）→ 管理員重設 LDAP 密碼並執行停權同步，驗證員工無法再登入 |
| **S7** | `07-social-login.webm` | 會員 | 透過本機 `mock-oidc` 容器走 Google OIDC 授權首次註冊登入 → 檢視已綁定社群帳號 → 既有帳號未綁定時觸發 `link-required` 防護 → 登入後綁定 Google 帳號 → 啟用 2FA 後走社群登入依回呼動態顯示可用第二因子完成驗證（#237、#238） |

### 5. 輸出目錄、離線展示頁與交付方式

- **輸出目錄**：固定輸出至專案根目錄下的 `artifacts/scenario-videos/`，並將該輸出目錄加入 `.gitignore`（不納入 Git 版控）。
- **離線靜態展示頁**：於錄影完成後（或獨立執行產生器時）自動生成 `artifacts/scenario-videos/index.html`：
  - 零外部 CDN 與網路依賴，可於本機以 `file://` 直接開啟。
  - 列出 S1～S6 場景卡片（編號、標題、角色流程、步驟摘要、內嵌 HTML5 `<video controls preload="metadata">` 播放器），並依檔案是否存在即時標示「已錄製／尚未錄製」。
- **操作指令與文件**：
  - 於根目錄 `package.json` 新增 `record:scenarios`（執行全部或指定單一劇本並更新展示總覽頁）與展示頁重產腳本。
  - 更新 `README.md` 補充隔離錄影環境啟動、執行錄影與檢視展示頁之說明。
  - 新增選配的手動觸發 GitHub Actions 工作流（`workflow_dispatch`，可選全部或單一場景），完成後上傳 `artifacts/scenario-videos/` 為保留 14 天的 Artifact；不納入 PR 必跑 CI。

---

## Testing Decisions

- **最高測試接縫（Single High Seam）**：以「隔離錄影 Docker Compose 環境 ＋ 真實 Chromium 瀏覽器端到端操作」作為唯一最高接縫，每個場景劇本本身即同時驗證跨服務真實業務行為（UI 操作、OAuth 跳轉、Cookie 隔離、Mailpit／SMSpit／OpenLDAP 互動與狀態斷言）與影片產出完整性。
- **驗證項目**：
  1. **隔離防護驗證**：未設定 `E2E_DEMO_HUB_PORT`、設為 `8094` 或與其他 `E2E_*_PORT` 衝突時，錄影設定須在送出任何請求前中止並回報明確錯誤。
  2. **場景劇本與產出驗證**：於全新隔離錄影環境執行 `npm run record:scenarios`，全部 6 支劇本須綠燈通過，且 `artifacts/scenario-videos/` 產出 6 支非空 `.webm`（`01`～`06`）與可離線渲染的 `index.html`。
  3. **零回歸驗證**：既有 `npm run check`（含 TypeScript 型別檢查、腳本語法檢查與文件產出同步）與既有無 DemoHub 隔離環境下的 `npm run test:e2e` 須全數通過，不受錄影套件影響。
- **既有先例**：延續專案既有的 `e2e/specs/third-party-field-consent-e2e.spec.ts`、`e2e/specs/admin-web-member-suspension.spec.ts`、`e2e/specs/admin-web-create-employee.spec.ts` 與 `e2e/support/isolation-guard.ts` 設計風格。

---

## Out of Scope

- **S7 社群登入（Social Login）真實 OAuth 跳轉錄影**：已於 #237 補齊本機 `mock-oidc` 容器與 `07-social-login.scenario.ts` 錄影（第一階段僅交付 S1～S6）。
- **影片轉檔與後製**：已於 #239 補齊片頭去空白、WebVTT 字幕與 `edge-tts` 繁中旁白（第一階段僅交付無聲純畫面）。
- **產品程式碼改動**：不修改任何後端 API（`identity-api`、`developer-api`、`admin-api`、`demo-hub`）與前端 SPA（`member-web`、`developer-web`、`admin-web`、`demo-hub/web`）的業務邏輯或畫面結構。
- **領域詞彙與 ADR 變更**：不在 `GLOSSARY.md` 新增錄影工具詞彙，也不另行撰寫 ADR。
- **PR 強制 CI 錄影**：不在每次 Pull Request 自動執行整套錄影，避免拖慢日常開發回饋速度。

---

## Further Notes

- `tsconfig.e2e.json` 目前納入 `e2e` 與 `playwright.config.ts`；新增 `playwright.record.config.ts` 與 `e2e/scenarios/` 時須確保通過 `npm run check` 的型別檢查（必要時將 `playwright.record.config.ts` 一併納入 `tsconfig.e2e.json`）。
- 由於 `npm run check` 會驗證 `docs:build` 同步與 `scripts/*.sh`、`scripts/tickets/*.sh` 語法，凡有調整 `scripts/tickets/env.sh` 或文件，提交前皆須執行 `npm run check` 確認通過。
