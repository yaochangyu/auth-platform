# 功能規格書：會員中心 Facebook 社群登入整合

> 對應想法單：GitHub Issue #219
> 基礎規格：[會員中心第三方社群登入](./social-login-spec.md)
> 相關架構決策：[ADR 0014：社群登入：外部身分、綁定規則與無密碼會員](../adr/0014-social-login-identity-and-linking.md)

## Problem Statement

會員中心已規劃五家社群登入（Social Login）提供者，在 Google、Microsoft、LINE 與 Apple 之後，仍缺少台灣及全球廣泛使用的 **Facebook**。缺乏 Facebook 登入會提高習慣以 Facebook 帳號註冊與登入的自然人會員門檻。

將 Facebook 接入既有社群登入架構時，有五個 Facebook 特有的技術、安全與合規風險必須在規格中明確處理：

- **純 OAuth 2.0、無 OIDC Discovery 與 ID Token**：Facebook 網頁登入不提供標準 OIDC Discovery 文件與 `id_token`，必須在授權碼換取 Access Token 後額外呼叫 Graph API `/me` 取得使用者資料，且使用者識別欄位為 App-Scoped User ID（`id`）而非標準 `sub`。
- **套件內建整合已過期且無法覆寫**：OpenIddict 7.5.0 內建的 Facebook 整合將端點寫死為已於 2025-05-14 淘汰的 Graph API `v16.0`，且缺乏覆寫版本或指向測試假端點的介面，直接使用將導致不可控的版本強制升級與正式／測試雙軌分岐。
- **Graph API 伺服器端安全簽章要求**：若 Meta 應用程式後台啟用「Require App Secret」，所有伺服器對 `/me` 的呼叫若未附帶合法 `appsecret_proof`（HMAC-SHA256）將被直接拒絕。
- **Email 不穩定且無 `email_verified` 聲明**：Graph API `/me` 不提供 `email_verified`，Facebook 帳號可能僅以手機註冊（完全無 Email）或隨時修改、取消勾選 Email 權限；若誤信 Email 自動綁定既有會員，將造成帳號接管風險。
- **Email 權限與平台審查限制**：未核准或暫不請求 `email` 權限時須能降級運作；同時 Meta App Live Mode 要求提供資料刪除指示網址或回呼端點，本階段須明確界定合規作法。

## Solution

依既有的社群登入架構與 ADR 0014 規則，在會員中心補齊第五家社群登入提供者 **Facebook**（提供者代碼 `facebook`）：

- **單一純 OAuth 2.0 實作路徑**：不使用寫死 `v16.0` 的內建整合，正式環境與自動化測試統一採用 OpenIddict Client 通用 OAuth 2.0 靜態設定（機密用戶端 `client_secret_post`＋內建簽章加密 `state` 與瀏覽器 correlation cookie），支援可設定之 Graph API 版本（預設 `v22.0`）與測試覆寫基底位址。
- **安全呼叫 Graph API `/me` 與 `id` → `sub` 映射**：換得 Access Token 後以 `Authorization: Bearer` Header 呼叫 `/me`（避免 Access Token 落入 URL 與伺服器存取日誌），於 GET 查詢參數附帶 `fields` 與小寫十六進位 UTF-8 HMAC-SHA256 `appsecret_proof`，並將回應之 `id` 映射為標準 `sub` 聲明，無縫銜接既有外部登入回呼流程。
- **嚴格 Email 信任邊界與 `RequestEmail` 降級開關**：比照 Microsoft 與 LINE，Facebook 回傳的 Email 一律視為未驗證、永不自動綁定既有會員（碰撞時導回登入頁並提示先以原方式登入再手動綁定）；無對應會員且有可用 Email 時自動建立無密碼會員（Passwordless Member）並標記 Email 未驗證；無可用 Email 時導向既有補填 Email 流程。另提供選用 `RequestEmail` 開關（預設開啟），關閉時僅請求 `public_profile` 與 `id,name` 並全數銜接補填流程。
- **完整體驗、品牌合規與明確合規邊界**：登入頁新增符合 Meta 官方品牌規範（Facebook Blue `#1877F2` 藍底、純白文字與官方「f」標誌）的「使用 Facebook 登入」按鈕；會員中心的外部身分（External Identity）綁定管理、提示訊息與登入紀錄（LoginAttempt）同步支援 Facebook；完整維持二階段驗證（Second Factor）、信任裝置（Trusted Device）、停權擋下與員工（Employee）禁用規則。Meta App Live Mode 以靜態資料刪除指示網址滿足要求，本階段不實作 Meta 回呼端點。

## User Stories

### 登入與註冊
1. As a 訪客, I want 在會員登入頁看到符合 Facebook 品牌識別的「使用 Facebook 登入」按鈕, so that 我能快速辨識並以 Facebook 帳號登入。
2. As a 首次以 Facebook 登入且提供可用 Email 的訪客, I want 系統自動為我建立無密碼會員並標記 Email 為未驗證, so that 我不必重填註冊表單，且系統維持一致的 Email 驗證安全標準。
3. As a 首次以 Facebook 登入但未取得 Email（例如帳號僅綁手機、在 Facebook 授權頁取消勾選 Email、或平台關閉 `RequestEmail`）的訪客, I want 被導向補填 Email 頁並完成驗證碼驗證後建立會員, so that 我仍能順利完成註冊與登入。
4. As a 首次以 Facebook 登入但回傳格式不合法、超過 254 字元或屬保留網域 Email 的訪客, I want 系統將其視為無可用 Email 並引導至補填流程, so that 註冊流程不會因異常資料中斷。
5. As a 首次以 Facebook 登入但 `/me` 未回傳姓名的訪客, I want 系統自動以可用 Email（或補填完成之 Email）的 `@` 前段（截斷至 50 字元）作為顯示名稱, so that 我能無阻礙地完成註冊。
6. As a 回訪的 Facebook 會員, I want 以同一個 Facebook 外部身分一鍵登入並更新最後登入時間, so that 我能獲得與其他提供者一致的快速登入體驗。
7. As a 會員, I want 透過 Facebook 登入後正確回到我原本要前往的頁面（包含第三方應用程式的授權流程）, so that 授權與瀏覽流程不會被打斷。
8. As a 在 Facebook 授權頁取消同意的訪客, I want 被導回登入頁並看到清楚的失敗提示, so that 我知道登入未完成並可重新操作。

### 綁定既有帳號與解除綁定
9. As a 既有會員（無論本站 Email 是否已驗證）, I want 使用同 Email 的 Facebook 帳號首次登入時永不自動綁定, so that 沒有人能利用 Facebook 缺乏 `email_verified` 聲明的特性接管我的帳號。
10. As a 既有會員, I want Facebook 首次登入命中本站既有 Email 時被引導回登入頁並看到「請先以原本的方式登入，再到會員中心綁定 Facebook 帳號」提示, so that 我清楚接下來該怎麼做。
11. As a 已登入會員, I want 在會員中心「已綁定的社群帳號」區塊發起綁定 Facebook, so that 我日後能以 Facebook 登入既有帳號。
12. As a 已登入會員, I want 在手動綁定 Facebook 過程中若於提供者端取消授權或發生外部錯誤時，被導回原發起綁定頁面並帶錯誤狀態, so that 操作流程不跳離會員中心且與其他提供者一致。
13. As a 會員, I want 在會員中心看到已綁定的 Facebook 外部身分、綁定時間與最後登入時間, so that 我能掌握所有登入管道。
14. As a 會員, I want 嘗試綁定已被其他會員使用、或重複綁定 Facebook 時被明確拒絕並導回錯誤狀態, so that 外部身分不會混淆或遭搶佔。
15. As a 會員, I want 輸入目前密碼解除 Facebook 綁定, so that 該 Facebook 外部身分立即採軟刪除失效且不會再被自動綁回。
16. As a 無密碼會員, I want 在解除 Facebook 綁定前被提示須先設定密碼, so that 我不會把自己鎖在帳號之外。

### 二階段驗證、安全與帳號限制
17. As a 已啟用二階段驗證的會員, I want 以 Facebook 登入後仍須通過第二因子驗證, so that 我的帳號安全不會因社群登入而被繞過。
18. As a 已在信任裝置登入的會員, I want 以 Facebook 登入時套用相同的信任裝置規則, so that 使用體驗與密碼登入一致。
19. As a 停權（Suspended）或未啟用（Pending）的會員, I want 以 Facebook 登入同樣被拒絕並留下失敗紀錄, so that 處分與狀態控管不會被繞過。
20. As a 員工（LDAP 密碼來源）, I want 維持不能以 Facebook 登入或綁定 Facebook 的限制, so that 內部帳號治理規則保持一致。
21. As a 會員, I want 登入紀錄中以「Facebook」清楚標示 Facebook 社群登入嘗試, so that 我能檢視異常登入並辨識來源。
22. As a 平台營運, I want Facebook 授權流程具備簽章加密 `state` 與瀏覽器 correlation cookie 防護、呼叫 `/me` 時一律以 Bearer Header 傳遞 Access Token 並附帶 HMAC-SHA256 `appsecret_proof`, so that 登入流程能防範 CSRF、權杖外洩與偽造請求。
23. As a 平台營運, I want 當 Facebook Token 端點失敗、Graph API `/me` 回傳錯誤或缺少使用者 `id` 時，系統統一導回失敗狀態而不回 500 亦不洩漏密鑰或外部錯誤細節, so that 異常狀況安全可控。

### 營運設定與擴充
24. As a 平台營運, I want 透過環境變數獨立開關 Facebook 並注入 App ID、App Secret 與可選的 Graph API 版本, so that 機密不進版控、可單獨停用且未來升版無須改碼重佈。
25. As a 平台營運, I want 在尚未完成或暫不請求 Meta Email 權限時，能透過 `RequestEmail` 開關降級為僅請求 `public_profile`, so that 系統仍可正常上線並經由補填 Email 流程完成註冊。
26. As a 平台營運, I want 當 Facebook 未啟用、缺必填憑證、或 `GraphApiVersion`／`Issuer` 設定格式無效時，系統採 Fail-Closed 視同未啟用（不進清單、端點回 404、啟動記警告且不印密鑰）, so that 錯誤設定不會拖垮全站或造成安全缺口。

## Implementation Decisions

- **單一純 OAuth 2.0 實作路徑**：
  - 不使用 OpenIddict 7.5.0 內建的 Facebook 整合（其寫死已淘汰的 Graph API `v16.0` 且無法覆寫版本或測試端點），亦不引入額外第三方 OAuth 套件。
  - 正式環境與自動化測試統一採用 OpenIddict Client 通用 OAuth 2.0 註冊（提供者代碼 `facebook`，回呼路徑 `/api/v1/auth/external/facebook/callback`）搭配靜態端點設定：
    - 正式環境（未設定 `Issuer`）：授權端點 `https://www.facebook.com/{GraphApiVersion}/dialog/oauth`、Token 端點 `https://graph.facebook.com/{GraphApiVersion}/oauth/access_token`、UserInfo 端點 `https://graph.facebook.com/{GraphApiVersion}/me`。
    - 測試環境（設定 `Issuer`）：將基底位址正規化尾斜線後，統一組裝為 `{Issuer}/{GraphApiVersion}/dialog/oauth`、`{Issuer}/{GraphApiVersion}/oauth/access_token`、`{Issuer}/{GraphApiVersion}/me`，確保版本驗證、端點組裝與事件管線完全一致。
  - 靜態 OAuth 2.0 設定宣告 `authorization_code` 授權類型、`code` 回應類型、`query` 回應模式與機密用戶端 `client_secret_post` 驗證方式；**不宣告 `JwksUri` 與 `CodeChallengeMethodsSupported`**（Facebook 無 `id_token`，且其 PKCE 屬於省略 `client_secret` 的公用用戶端模式，與機密用戶端衝突）。CSRF 防護由 OpenIddict Client 內建的簽章加密 `state` 與瀏覽器 correlation cookie 處理。
- **Graph API `/me`、`appsecret_proof` 與 `id` → `sub` 映射**：
  - 換得 Access Token 後，OpenIddict Client 以 RFC 6750 的 `Authorization: Bearer <access_token>` Header 呼叫 `/me`（Access Token 不放 URL 查詢字串，避免進入存取日誌）。
  - 於 OpenIddict Client 的 UserInfo 請求準備事件中（嚴格限定僅針對提供者名稱 `facebook`，不影響其他提供者），在 `/me` GET 請求的**查詢參數（query parameters）**附加：
    - `fields`：`RequestEmail` 為 `true` 時為 `id,name,email`；為 `false` 時為 `id,name`。
    - `appsecret_proof`：以 UTF-8 編碼之 `ClientSecret` 位元組為金鑰、UTF-8 編碼之 `access_token` 位元組為訊息，計算 HMAC-SHA256 並輸出為**小寫十六進位字串**（每次呼叫一律附帶，無論 Meta 後台是否開啟「Require App Secret」皆相容）。
  - 於 OpenIddict Client 的 UserInfo 回應／聲明填入事件中（嚴格限定僅針對 `facebook`），將 `/me` 回傳 JSON 的 `id`（App-Scoped User ID）映射為標準 `sub` 聲明，使既有外部認證回呼控制器無須為 Facebook 特判即可統一讀取 `sub`、`email` 與 `name`。
  - 使用者取消授權（`access_denied`）、Token 端點錯誤、Graph API `/me` 回傳錯誤（如 `OAuthException` 400／401）或 `/me` 缺少 `id`（或空白）時，皆透過既有錯誤直通（error passthrough）交回外部認證回呼控制器統一處理：登入流程導回會員登入頁 `social=error&code=failed`，手動綁定流程導回原發起綁定頁 `returnUrl?social=error&code=failed`，不回 500 亦不洩漏密鑰或外部錯誤詳情。
  - `/me` 缺少 `name`（或空白）時，沿用既有顯示名稱回退規則（以可用 Email 或補填完成之 Email 的 `@` 前段截斷至 50 個 Unicode 字元）。
- **Email 信任策略與自動綁定邊界**：
  - Facebook 不列入可信 `email_verified` 提供者清單（比照 Microsoft 與 LINE，一律視為未驗證）。
  - 同 Email 既有會員碰撞（含 `Active`、`Pending`、`Suspended`、LDAP 員工，不分大小寫）永不自動綁定，一律導回 `social=link-required&provider=facebook`；無對應會員且有可用 Email（格式合法、不超過 254 字元、排除 `@void.invalid`）時建立無密碼會員並標記 Email 未驗證；無可用 Email（含 `RequestEmail=false` 或使用者於 Facebook 授權頁取消勾選 `email`）時平滑導向既有補填 Email 流程。
  - 二階段驗證、信任裝置、登入紀錄、停權擋下、員工禁用與軟刪除解除綁定全數沿用既有社群登入核心流程，不另建例外分支。
- **設定契約、`RequestEmail` 與 Fail-Closed 驗證**：
  - 設定節為 `Social:Facebook`（環境變數前綴 `Social__Facebook__`），欄位包含：`Enabled`（bool）、`ClientId`（string）、`ClientSecret`（string）、`RequestEmail`（bool，預設 `true`）、`GraphApiVersion`（string，未設定時預設 `v22.0`）、`Issuer`（string，選用）。
  - 授權請求 scope 依 `RequestEmail` 決定：`true` 時為 `public_profile` 與 `email`；`false` 時僅為 `public_profile`。**不可帶入** OIDC 的 `openid` 或 `profile` scope。
  - **Fail-Closed 驗證細節**：符合以下任一條件時，視同未啟用（不進提供者清單、登入／綁定端點回 404），啟動時記錄警告且**絕不**在日誌輸出 `ClientSecret`，不讓服務崩潰：
    - `Enabled` 非 `true`；
    - `ClientId` 或 `ClientSecret` 為 null、空字串或僅含空白字元（`IsNullOrWhiteSpace`）；
    - `GraphApiVersion` 已設定（非 `null`，包含明確設為空字串或空白）且不符合 `^v\d+\.\d+$`；
    - `Issuer` 已設定（非空）但無法解析為合法絕對 URI，或其 URI scheme 非 `http` 或 `https`。
- **API 契約（API First）**：
  - OpenAPI 規格的 `SocialProvider` enum 與 `LoginAttempt.method` enum 加入 `facebook`；既有外部登入、回呼、綁定管理與補填端點皆由 `{provider}` 共用，無須新增端點。
  - 更新規格與文件後一律透過既有文件建置腳本重新產出合併 OpenAPI 規格與平台導讀（不手改產出物）。
- **前端會員中心（`member-web`）**：
  - 社群登入按鈕元件新增 Facebook 品牌樣式：底色 Facebook Blue `#1877F2`、純白 `#FFFFFF` 文字與官方「f」SVG 標誌（置於文案前，Hover `#166FE5`，loading／disabled 狀態維持清晰對比），文案採全站一致的「使用 Facebook 登入」。
  - 同步於前端提供者型別定義、已綁定外部身分清單名稱對照、社群登入回呼提示名稱對照與登入紀錄方式名稱對照補上 `facebook` → `Facebook`。
- **領域與架構文件**：
  - Facebook 架構決策（純 OAuth 2.0 單一路徑、Graph API 版本與 `appsecret_proof`、Email 未驗證、`RequestEmail` 與不實作資料刪除回呼之取捨）已收錄於 ADR 0014；領域詞彙沿用既有 `GLOSSARY.md`（不新增詞彙，僅於 `External Identity` 範例補上 Facebook）。

## Testing Decisions

- **好測試的原則**：只驗證外部可觀察行為（HTTP 狀態碼、重新導向網址與查詢參數、Cookie、資料庫紀錄、前端畫面渲染），不測內部實作細節。
- **最高測試接縫**：
  1. **後端整合測試接縫（既有）**：會員中心 API 的 `WebApplicationFactory` ＋ Testcontainers PostgreSQL，不連向真實 Meta／Facebook 伺服器。
  2. **行程內假 Facebook 提供者（新增獨立測試替身）**：因 Facebook 是五家提供者中唯一沒有 OIDC Discovery 與 `id_token` 的純 OAuth 2.0 + UserInfo 提供者，於後端測試支援模組新增獨立的 `FakeFacebookProvider`（`HttpMessageHandler`），與既有 `FakeOidcProvider` 職責分離。該替身模擬 `/{version}/dialog/oauth`、`/{version}/oauth/access_token`（僅回 `access_token`、不回 `id_token`，並可模擬非 200 錯誤）與 `/{version}/me`（驗證 `Authorization: Bearer` Header、GET 查詢參數 `fields` 與 UTF-8 HMAC-SHA256 小寫十六進位 `appsecret_proof`，回傳 `{ id, name?, email? }` 或 `OAuthException` 400／401 錯誤）。
  3. **前端與跨服務驗證接縫（既有）**：前端靜態型別檢查與建置，搭配既有隔離 compose 環境的 Playwright 瀏覽器 E2E 測試。
- **後端 BDD 必測情境（沿用既有社群登入 BDD 套件結構）**：
  1. **設定註冊與 Fail-Closed**：有效設定啟用 `facebook` 時提供者清單含 `facebook`、授權請求帶 `public_profile` 與 `email`（不含 `openid`／`profile`）；缺少或空白 `ClientId`／`ClientSecret`、`GraphApiVersion` 格式無效（含明確設為空字串）、或 `Issuer` 格式／scheme 無效（如非 `http`/`https`）時皆 Fail-Closed 視同未啟用（端點回 404）。
  2. **首次純 OAuth 2.0 登入（無 `id_token`＋`/me`＋`appsecret_proof`）**：驗證換票僅回 `access_token`、`/me` 以 `Authorization: Bearer` Header 呼叫並於 GET 查詢參數帶 `fields=id,name,email` 與正確 UTF-8 HMAC-SHA256 小寫 `appsecret_proof`、`id` 映射為外部身分 `Subject`；建立無密碼會員且 Email 標記未驗證、登入紀錄方式為 `facebook`；同時確認其他 OIDC 提供者未受 Facebook 事件干擾。
  3. **回訪登入與 2FA**：同 `(facebook, id)` 再次登入直接進入既有會員並更新最後登入時間；已啟用 2FA 時正常要求第二步，信任裝置規則不變。
  4. **同 Email 既有會員永不自動綁定**：`/me` 回傳的 Email 與本站已驗證會員相同時不自動綁定，導回 `social=link-required&provider=facebook`。
  5. **補填 Email 流程（兩種成因）**：
     - `RequestEmail = true` 但使用者於授權頁取消勾選 `email` 致 `/me` 未回傳 `email` → 導向補填 Email 流程並成功建立會員。
     - `RequestEmail = false` → 授權請求僅帶 `public_profile`、`/me` 僅請求 `fields=id,name` → 導向補填 Email 流程。
  6. **缺 `name` 回退**：`/me` 未回傳 `name`（或空白）時，顯示名稱退回 Email `@` 前段並截斷至 50 字元。
  7. **錯誤與異常處理（含登入與手動綁定）**：
     - 登入流程中：使用者取消授權（`access_denied`）、Token 端點（`/oauth/access_token`）回傳非 200 錯誤、Graph API `/me` 回傳 `OAuthException`（或 `appsecret_proof` 驗證失敗）、或 `/me` 缺少 `id` → 統一導回登入頁 `social=error&code=failed`，不回 500。
     - 手動綁定流程中：已登入會員於提供者端取消授權或 `/me` 發生錯誤 → 導回發起綁定頁 `returnUrl?social=error&code=failed`（與既有提供者一致）。
  8. **綁定管理與安全規則回歸**：已登入會員手動綁定 Facebook、解除綁定（需密碼＋軟刪除，解除後再次登入得 `link-required`）、停權會員與 LDAP 員工帳號擋下。
- **前端與回歸驗證**：
  - 前端型別檢查與建置驗證通過。
  - 隔離環境 Playwright E2E 涵蓋 Facebook 品牌按鈕呈現與登入頁整合，並於併回前執行完整後端測試、隔離 E2E、文件建置與 commit 前檢查。

## Out of Scope

- Meta 資料刪除回呼（Data Deletion Callback）與取消授權回呼（Deauthorize Callback）端點（Live Mode 以靜態資料刪除指示網址滿足要求，自動解析 `signed_request` 並軟刪除外部身分留待未來獨立工單）。
- Facebook SDK 前端 JavaScript 登入、原生行動端 Facebook Limited Login（OIDC），以及存取 Facebook 非基本資料（大頭貼持久化、好友名單、貼文等）。
- 開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入流程。
- 自動化測試連向真實 Meta／Facebook 伺服器，或自動化進行 Meta for Developers 應用程式建立、企業驗證與 App Review。
- 修改 ADR 0014 已定之核心社群登入機制（如身分唯一性、不儲存提供者 Token、軟刪除策略、無密碼會員設定密碼流程、2FA 與信任裝置規則、員工禁用社群登入）。

## Further Notes

- 維運於正式環境上線 Facebook 登入（Meta App Live Mode）前，須於 Meta App 設定填寫靜態「資料刪除指示網址（Data Deletion Instructions URL）」（說明會員可至會員中心解除 Facebook 綁定或聯絡客服），並依需要確認 `email` 權限狀態；若暫未取得或不想請求 Email 權限，可先設 `Social__Facebook__RequestEmail=false`，由既有補填 Email 流程承接。
- 建議於 Meta App 後台開啟「Require App Secret」；本規格已強制每次 `/me` 呼叫皆附帶 `appsecret_proof`，開啟後無須額外調整程式。
- 實作完成後，須同步更新社群登入進度交接文件（標示 5 家提供者全部完成與 `Social__Facebook__*` 維運設定說明）並執行文件建置腳本同步產出物。
