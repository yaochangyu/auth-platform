# 功能規格書：會員中心 LINE 社群登入整合

> 對應想法單：GitHub Issue #217
> 基礎規格：[會員中心第三方社群登入](./social-login-spec.md)
> 相關架構決策：[ADR 0014：社群登入：外部身分、綁定規則與無密碼會員](../adr/0014-social-login-identity-and-linking.md)

## Problem Statement

會員中心已完成 Google 與 Microsoft 社群登入（Social Login），但台灣自然人會員最常使用的 LINE 尚未納入。沒有 LINE 登入選項會增加註冊與回訪的摩擦，且與既有會員使用習慣存在落差。

直接把 LINE 接入既有社群登入架構，有三個 LINE 特有的技術與安全風險必須在規格中明確處理：

- **簽章演算法與 Discovery 不一致**：LINE Login 的 OpenID Connect Discovery 僅公開 `ES256` 公鑰（JWKS），但 Token 端點預設卻以 `HS256`（Channel Secret）簽發 ID Token；若直接以標準 OIDC Client 註冊而不處理此差異，線上驗證簽章會失敗。
- **無 `email_verified` 聲明**：LINE ID Token Payload 不包含 `email_verified` 欄位。若誤將「有回傳 Email」視為已驗證並自動綁定既有會員，將重演帳號預先佔用（Account Takeover）風險。
- **Email 權限需另行審核**：LINE Login Channel 若尚未在 LINE Developers Console 核准 Email address permission，授權請求帶入 `email` scope 會直接觸發 `invalid_scope` 阻斷登入，導致未核准環境或新 Channel 無法啟用 LINE 登入。

## Solution

依既有的社群登入架構與 ADR 0014 規則，在會員中心新增第三家社群登入提供者 **LINE**（提供者代碼 `line`）：

- **標準非對稱驗簽**：以通用 OIDC 方式註冊 LINE，並在向 LINE 換發 Token 的請求中自動附帶 `id_token_key_type=JWK`，使 LINE 改以 `ES256` 簽發 ID Token，統一走標準 JWKS 非對稱驗簽（且不影響 Google、Microsoft 的請求）。
- **嚴格 Email 信任邊界**：比照 Microsoft，LINE 回傳的 Email 一律視為未驗證、永不自動綁定既有會員（一律引導先以原方式登入再手動綁定）；無對應會員時自動建立無密碼會員（Passwordless Member）並標記 Email 未驗證；無可用 Email 時導向既有補填 Email 流程。
- **Email Scope 降級開關**：提供選用設定開關控制是否請求 `email` scope（預設開啟）；尚未核准 Email 權限的 Channel 可關閉該開關，改只請求 `openid` 與 `profile`，平滑銜接補填 Email 流程而不觸發 `invalid_scope`。
- **完整體驗與品牌合規**：登入頁新增符合 LINE 官方品牌規範（LINE Green `#06C755`、官方圖示、互動遮罩）的「使用 LINE 登入」按鈕；會員中心的已綁定外部身分（External Identity）管理、提示訊息與登入紀錄（LoginAttempt）同步支援 LINE；完整維持既有二階段驗證（Second Factor）、信任裝置（Trusted Device）、停權擋下與員工（Employee）禁用規則。

## User Stories

### 登入與註冊
1. As a 訪客, I want 在會員登入頁看到符合 LINE 品牌識別的「使用 LINE 登入」按鈕, so that 我能快速辨識並以 LINE 帳號登入。
2. As a 首次以 LINE 登入且提供有效 Email 的訪客, I want 系統自動為我建立無密碼會員並標記 Email 為未驗證, so that 我不必重填註冊表單，且系統維持一致的 Email 驗證安全標準。
3. As a 首次以 LINE 登入但 LINE 未回傳 Email（未核准權限、取消勾選或帳號未設信箱）的訪客, I want 被導向補填 Email 頁並完成驗證碼驗證後建立會員, so that 我仍能順利完成註冊與登入。
4. As a 首次以 LINE 登入但回傳格式不合法或過長 Email 的訪客, I want 系統將其視為無可用 Email 並引導至補填流程, so that 註冊流程不會因異常資料中斷。
5. As a 回訪的 LINE 會員, I want 以同一個 LINE 外部身分一鍵登入, so that 我能獲得與 Google、Microsoft 一致的快速登入體驗。
6. As a 會員, I want 透過 LINE 登入後正確回到我原本要前往的頁面（包含第三方應用程式的授權流程）, so that 授權與瀏覽流程不會被打斷。
7. As a 在 LINE 授權頁取消同意的訪客, I want 被導回登入頁並看到清楚的失敗提示, so that 我知道登入未完成並可重新操作。

### 綁定既有帳號與解除綁定
8. As a 既有會員（無論本站 Email 是否已驗證）, I want 使用同 Email 的 LINE 帳號首次登入時永不自動綁定, so that 沒有人能利用 LINE 缺乏 `email_verified` 聲明的特性接管我的帳號。
9. As a 既有會員, I want LINE 首次登入命中本站既有 Email 時被引導回登入頁並看到「請先以原本的方式登入，再到會員中心綁定 LINE 帳號」提示, so that 我清楚接下來該怎麼做。
10. As a 已登入會員, I want 在會員中心「已綁定的社群帳號」區塊發起綁定 LINE, so that 我日後能以 LINE 登入既有帳號。
11. As a 會員, I want 在會員中心看到已綁定的 LINE 外部身分、綁定時間與最後登入時間, so that 我能掌握所有登入管道。
12. As a 會員, I want 嘗試綁定已被其他會員使用、或重複綁定 LINE 時被明確拒絕並導回錯誤狀態, so that 外部身分不會混淆或遭搶佔。
13. As a 會員, I want 輸入目前密碼解除 LINE 綁定, so that 該 LINE 外部身分立即失效且不會再被自動綁回。
14. As a 無密碼會員, I want 在解除 LINE 綁定前被提示須先設定密碼, so that 我不會把自己鎖在帳號之外。

### 二階段驗證、安全與帳號限制
15. As a 已啟用二階段驗證的會員, I want 以 LINE 登入後仍須通過第二因子驗證, so that 我的帳號安全不會因社群登入而被繞過。
16. As a 已在信任裝置登入的會員, I want 以 LINE 登入時套用相同的信任裝置規則, so that 使用體驗與密碼登入一致。
17. As a 停權（Suspended）或未啟用（Pending）的會員, I want 以 LINE 登入同樣被拒絕, so that 處分與狀態控管不會被繞過。
18. As a 員工（LDAP 密碼來源）, I want 維持不能以 LINE 登入或綁定 LINE 的限制, so that 內部帳號治理規則保持一致。
19. As a 會員, I want 登入紀錄中以「LINE」清楚標示 LINE 社群登入嘗試, so that 我能檢視異常登入並辨識來源。
20. As a 平台營運, I want LINE 登入的 state、nonce、PKCE 與 `ES256` 非對稱簽章驗證皆走標準 OIDC 驗證流程, so that 回呼與身分權杖無法被偽造或重放。

### 營運設定與擴充
21. As a 平台營運, I want 透過環境變數獨立開關 LINE 並注入 Client ID 與 Client Secret, so that 機密不進版控且必要時可單獨停用 LINE。
22. As a 平台營運, I want 只填啟用開關、Client ID 與 Client Secret 就能使用 LINE 官方預設端點, so that 設定出錯的機會降到最低。
23. As a 平台營運, I want 在 LINE Channel 尚未核准 Email address permission 時，能透過設定開關停用 `email` scope, so that 測試或初期上線環境不會因 `invalid_scope` 阻斷登入，仍可經由補填 Email 流程運作。
24. As a 平台營運, I want 未啟用 LINE 時登入頁不顯示 LINE 按鈕、外部登入端點回 404, so that 未就緒的提供者不會暴露給使用者。

## Implementation Decisions

- **OpenIddict 通用 OIDC 註冊**：專案使用的 OpenIddict 7.5.0 無內建 LINE WebIntegration 提供者，因此 LINE 採通用 OIDC 註冊，提供者代碼為 `line`，預設 Issuer 為 `https://access.line.me`（無尾斜線，對齊 LINE Discovery），回呼路徑為 `/api/v1/auth/external/line/callback`。不引入額外第三方 OAuth 套件。
- **強制 `ES256`＋JWKS 驗簽**：在 OpenIddict Client 的 Token 請求準備事件中，僅針對提供者名稱為 `line` 的請求附加 `id_token_key_type=JWK` 表單參數，讓 LINE 回傳 `ES256` 簽章的 ID Token 並由既有 JWKS 機制驗證。判定條件以提供者名稱為準（不寫死比對正式 Issuer URL），確保測試環境覆寫 Issuer 時行為一致，且不得將該參數誤注入 Google 或 Microsoft 的請求。
- **Email 信任策略**：LINE 不列入可信 `email_verified` 提供者清單（比照 Microsoft，一律視為未驗證）。所有首次登入、既有會員比對（含 `Active`、`Pending`、`Suspended`、LDAP 員工，不分大小寫）、無密碼會員建立、補填 Email 流程、2FA、信任裝置、登入紀錄與軟刪除解除綁定，全數沿用既有外部認證與社群登入處理流程，不為 LINE 特製例外分支。
- **設定契約與 `email` scope 開關**：
  - 設定節為 `Social:Line`（環境變數前綴 `Social__Line__`），包含既有欄位 `Enabled`、`ClientId`、`ClientSecret`、`Issuer`（選用，預設 `https://access.line.me`）。
  - 新增選用布林設定 `RequestEmail`（環境變數 `Social__Line__RequestEmail`，未設定時預設為 `true`）：為 `true` 時請求 `openid`、`email`、`profile`；為 `false` 時僅請求 `openid`、`profile`，避免未核准 Email 權限之 LINE Channel 回覆 `invalid_scope`。
- **API 契約（API First）**：OpenAPI 規格中的社群提供者列舉（`SocialProvider`）與登入紀錄方式列舉（`LoginAttempt.method`）加入 `line`，並於文件更新後以既有建置腳本重新產出合併規格與導讀檔（不手改產出物）。
- **前端會員中心（`member-web`）**：
  - 社群登入按鈕元件改為支援提供者個別品牌樣式與 SVG 圖示；LINE 按鈕遵守 LINE Login 官方規範：底色 `#06C755`、白色圖示與文字 `#FFFFFF`、圖示與文字間分隔線 `#000000` 8% 透明度、Hover 疊加 `#000000` 10% 透明度、Press 疊加 `#000000` 30% 透明度，並確保 loading／disabled 狀態維持清晰視覺對比度；按鈕文字採「使用 LINE 登入」。
  - 同步於前端社群提供者型別定義、已綁定外部身分清單名稱對照、社群登入回呼提示名稱對照與登入紀錄方式名稱對照補上 `line` → `LINE`。
- **領域與架構文件**：核心社群登入架構與 LINE 特有決策（`id_token_key_type=JWK`、`RequestEmail` 開關、Email 視為未驗證）已收錄於 ADR 0014；領域詞彙沿用既有 `GLOSSARY.md`，無新增詞彙。

## Testing Decisions

- **好測試的原則**：只驗證外部可觀察行為（HTTP 狀態碼、重新導向網址與查詢參數、Cookie、資料庫紀錄、前端畫面渲染），不測內部實作細節。
- **最高測試接縫（沿用既有接縫，不新增接縫）**：
  1. **後端整合測試接縫**：會員中心 API 的 `WebApplicationFactory` ＋ Testcontainers PostgreSQL ＋行程內假 OIDC 提供者（不連真實 LINE 伺服器）。
  2. **前端與跨服務驗證接縫**：前端靜態型別檢查與建置，搭配既有隔離 compose 環境的 Playwright 瀏覽器 E2E 測試。
- **假 OIDC 提供者擴充**：在維持既有 Google／Microsoft 預設行為（`RS256`、帶 `email_verified`）的前提下，擴充支援：
  - 可切換簽章演算法為 `ES256`（ECDSA P-256 金鑰，Discovery 宣告 `ES256` 並於 JWKS 回傳對應 EC 公鑰）。
  - 可啟用檢核 Token 請求表單必須包含 `id_token_key_type=JWK`（並能確認非 LINE 提供者不會送出該參數）。
  - 可省略 ID Token 中的 `email_verified` claim，模擬 LINE 真實 payload。
- **後端 BDD 必測情境（沿用既有社群登入 BDD 套件結構）**：
  1. **預設端點註冊**：僅設定 `Enabled`、`ClientId`、`ClientSecret` 啟用 `line` 時主機可正常啟動、提供者清單含 `line`，註冊之 Issuer 為 `https://access.line.me`、回呼為 LINE 回呼路徑、預設 scope 含 `openid`、`email`、`profile`。
  2. **`ES256`＋`id_token_key_type=JWK` 首次登入（有 Email、無 `email_verified`）**：驗證 Token 請求帶入 `id_token_key_type=JWK`、`ES256` 驗簽通過、建立無密碼會員且 Email 標記未驗證、登入紀錄方式為 `line`；同時驗證 Google／Microsoft 的 Token 請求未誤帶 `id_token_key_type=JWK`。
  3. **同 Email 既有會員永不自動綁定**：既有已驗證會員以同 Email 之 LINE 帳號首次登入，導回 `social=link-required&provider=line`，不自動綁定。
  4. **無可用 Email 走補填流程**：LINE ID Token 不含 `email`（或格式不合法）時導向 `social=email-required`，完成驗證碼驗證後建立會員並登入。
  5. **`Social__Line__RequestEmail=false` 降級模式**：未設定時預設帶 `email` scope；設為 `false` 時授權請求 `scope` 僅含 `openid` 與 `profile`（不含 `email`），且後續無 Email 情境正常銜接補填流程。
  6. **綁定、解除綁定與安全回歸**：已登入會員綁定／解除 LINE 外部身分；停權會員與 LDAP 員工帳號受既有規則擋下。
- **前端與回歸驗證**：
  - 前端型別檢查與建置驗證（`vue-tsc`、`vite build`）。
  - 於瀏覽器 E2E 補充至少一條 LINE 登入頁按鈕呈現（品牌樣式／文案）或登入紀錄顯示檢核，並於併回前執行全方案後端測試與隔離 E2E 回歸。

## Out of Scope

- Apple 與 Facebook 社群登入（後續階段處理）。
- LINE Messaging API、官方帳號加入好友（`bot_prompt`）、LINE 頭像下載或儲存。
- 開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入流程。
- 自動化測試連向真實 LINE 伺服器，或自動化申請 LINE Developers Console Channel 與 Email 權限審核。
- 修改 ADR 0014 已定之核心社群登入機制（如自動綁定條件、無密碼會員設定密碼流程、軟刪除策略、2FA 與信任裝置規則、員工禁用社群登入）。

## Further Notes

- 維運於正式環境啟用 LINE 登入前，若欲使用預設 `Social__Line__RequestEmail=true`，須先於 LINE Developers Console 完成 **Email address permission** 申請與核准；若暫未核准，可先設 `Social__Line__RequestEmail=false` 上線，讓新會員經由補填 Email 流程完成註冊。
- 實作完成後，須同步更新社群登入進度交接文件（標示 LINE 完成狀態與 `Social__Line__RequestEmail` 維運說明）並執行文件建置腳本同步產出物。
