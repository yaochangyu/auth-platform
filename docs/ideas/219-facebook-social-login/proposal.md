# 提案書：#219 Facebook 社群登入整合

> 對應想法單：GitHub Issue #219（[idea.md](./idea.md)）
> 對齊方式：`/grill-with-docs`（兩輪設計樹盤問 Q1–Q11 完成收斂，無未決分歧）
> 領域文件同步：`docs/adr/0014-social-login-identity-and-linking.md`（已補充 Facebook 決策）、`GLOSSARY.md`（不新增詞彙，僅於 `External Identity` 範例補上 Facebook）

## 1. 目標與範圍

在既有社群登入（Social Login）架構下補齊五家規劃中的最後一家提供者 **Facebook（Facebook Login）**（提供者代碼 `facebook`），支援訪客以 Facebook 登入與自動建立無密碼會員（Passwordless Member）、拿不到可用 Email 時走既有補填 Email 流程，以及既有會員於會員中心綁定／解除綁定 Facebook 外部身分（External Identity）。

**不在範圍內（Out of Scope）**：
- 不變更 ADR 0014 已定之核心社群登入規則（`(Provider, sub)` 識別、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set`、2FA 與信任裝置規則、員工禁止社群登入）。
- 不實作 Meta 資料刪除回呼（Data Deletion Callback）與取消授權回呼（Deauthorize Callback）端點：Meta App Live Mode 允許以靜態「資料刪除指示網址（Data Deletion Instructions URL）」取代回呼端點（引導會員至會員中心解除 Facebook 綁定或聯絡客服）；若未來需要自動解析 Meta `signed_request` 並軟刪除 `ExternalIdentity`，另立獨立工單實作。
- 不實作 Facebook SDK 前端 JavaScript 登入或原生行動端 Facebook Limited Login（OIDC），亦不存取 Facebook 非基本資料（大頭貼持久化、好友名單、貼文等）。
- 不實作開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入（仍共用會員登入）。
- 自動化測試不連向真實 Meta／Facebook 伺服器；Meta for Developers 建立應用程式、企業驗證（Business Verification）與 App Review 屬維運部署作業。

## 2. 已定設計決策

### 2.1 單一純 OAuth 2.0 實作路徑（不使用寫死 `v16.0` 的 `AddFacebook`）
- OpenIddict 7.5.0 內建 `UseWebProviders().AddFacebook(...)` 將端點寫死為已於 2025-05-14 淘汰的 Graph API `v16.0`，且未提供覆寫 Graph API 版本或測試端點的設定方法。
- **單一實作路徑**：正式環境與 BDD 測試統一採用 `OpenIddict.Client` 通用 OAuth 2.0 `OpenIddictClientRegistration` 搭配靜態 `OpenIddictConfiguration`（不依賴 OIDC Discovery，亦不引入額外第三方 OAuth 套件）：
  - **端點組裝**：
    - 未設 `Social:Facebook:Issuer`（正式環境）：
      - `AuthorizationEndpoint`：`https://www.facebook.com/{GraphApiVersion}/dialog/oauth`
      - `TokenEndpoint`：`https://graph.facebook.com/{GraphApiVersion}/oauth/access_token`
      - `UserInfoEndpoint`：`https://graph.facebook.com/{GraphApiVersion}/me`
    - 設定 `Social:Facebook:Issuer`（測試覆寫指向 `FakeFacebookProvider`，例如 `https://fake-facebook.test/`）：正規化尾斜線後組裝至同基底路徑並保留版本段：`{issuer}/{GraphApiVersion}/dialog/oauth`、`{issuer}/{GraphApiVersion}/oauth/access_token`、`{issuer}/{GraphApiVersion}/me`。
  - **純 OAuth 2.0 機密用戶端設定**：
    - `GrantTypesSupported = ["authorization_code"]`、`ResponseTypesSupported = ["code"]`、`ResponseModesSupported = ["query"]`、`TokenEndpointAuthMethodsSupported = ["client_secret_post"]`。
    - **不宣告 `JwksUri` 與 `CodeChallengeMethodsSupported`**：Facebook 機密用戶端於 `/oauth/access_token` 使用 `client_secret`（與 Facebook 公用用戶端 PKCE 流程互斥），且無 `id_token`；CSRF 防護由 OpenIddict Client 內建之簽章加密 `state` 權杖與瀏覽器 correlation cookie 負責。

### 2.2 Graph API `/me`、`appsecret_proof` 與 `id` → `sub` 映射
- 授權碼換取 `access_token`（無 `id_token`）後，OpenIddict Client 自動向 `UserInfoEndpoint`（`/me`）發起請求：
  - **存取權杖傳輸**：沿用 RFC 6750 的 `Authorization: Bearer <access_token>` Header（Facebook Graph API 原生支援，且避免 `access_token` 進入 URL 查詢字串與伺服器存取日誌）。
  - **請求參數**：於 OpenIddict Client UserInfo 請求事件（僅針對 `facebook`）附加：
    - `fields`：`RequestEmail = true` 時為 `id,name,email`；`RequestEmail = false` 時為 `id,name`。
    - `appsecret_proof`：每次一律以 `ClientSecret` 對 `access_token` 計算 **`lowercase_hex(HMAC-SHA256(key: ClientSecret, message: access_token))`** 並附帶（無論 Meta App 後台是否開啟「Require App Secret」皆相容且提升安全性）。
  - **Claim 映射**：於 OpenIddict Client UserInfo 回應／Claim 填入事件（僅針對 `facebook`）將 Graph API `/me` 的 `"id"`（App-Scoped User ID）映射為標準 `Claims.Subject`（`sub`），讓既有 `ExternalAuthController.Callback` 無須特判即可統一讀取 `Claims.Subject`、`Claims.Email`、`Claims.Name`。
  - **欄位邊界與錯誤處理**：
    - 使用者在 Facebook 取消授權（`error=access_denied`）、Token 端點失敗、Graph API `/me` 回傳錯誤（例如 `OAuthException` 400／401），或 `/me` 回傳缺少 `id`（或空白）時，均透過 `EnableErrorPassthrough()` 交由 `ExternalAuthController.Callback` 統一導回登入頁（或發起綁定頁）`social=error&code=failed`，不回 500、不洩漏密鑰或外部錯誤詳情。
    - `/me` 缺少 `name`（或空白）時，沿用既有 `SocialLoginHandler.DisplayNameFor` 規則（以可用 Email 或補填後之 Email 的 `@` 前段截斷 50 個 Unicode 字元）。

### 2.3 Email 信任策略與自動綁定邊界
- Facebook Graph API `/me` 不提供 `email_verified` 欄位，且 Facebook 帳號可能以手機註冊或隨時變更 Email。
- 比照 Microsoft 與 LINE：**Facebook 不列入 `EmailVerifiedTrusted`（`TrustsEmailVerified = false`）**，Email 一律視為未驗證：
  - **永不自動綁定**：若 `/me` 回傳的 Email 與本站既有會員相同（不分大小寫），一律不自動綁定，導回 `social=link-required&provider=facebook`。
  - **新會員建立**：無對應會員且有可用 Email（格式合法、不超過 254 字元、非保留網域 `@void.invalid`）時，自動建立無密碼會員並標記 Email 為**未驗證**（`EmailVerifiedAt = null`）。
  - **補填 Email**：拿不到可用 Email（`RequestEmail = false`、使用者在 Facebook 授權頁取消勾選 `email`、帳號僅綁手機無 Email、或格式不合法）時，平滑導向既有補填 Email 流程。

### 2.4 設定契約、`RequestEmail` 與 Fail-Closed 行為
設定節為 `Social:Facebook`（環境變數前綴 `Social__Facebook__`）：
- `Enabled`（bool）：獨立開關。
- `ClientId`（string）：Meta App ID。
- `ClientSecret`（string）：Meta App Secret。
- `RequestEmail`（bool，預設 `true`）：
  - `true`：請求 scopes `public_profile`、`email`（**不帶** OIDC 的 `openid`、`profile`），`/me` 請求 `fields=id,name,email`。
  - `false`：僅請求 scope `public_profile`，`/me` 請求 `fields=id,name`，供尚未通過或暫不請求 Meta Email 權限之環境降級，此時所有首次 Facebook 登入一律走補填 Email 流程。
- `GraphApiVersion`（string，預設 `v22.0`）：Graph API 版本，啟動時檢核格式符合 `^v\d+\.\d+$`，避免未來 Meta 淘汰舊版時需改碼重佈。
- `Issuer`（string，選用）：正式環境留空（使用雙網域）；測試環境覆寫指向 `FakeFacebookProvider`。
- **Fail-Closed**：`Enabled` 為 `false`，或缺少 `ClientId`／`ClientSecret`，或 `GraphApiVersion` 格式不符 `^v\d+\.\d+$`，或 `Issuer` 非合法絕對 URI 時，比照既有提供者視同未啟用（不進提供者清單、登入／綁定端點回 404），啟動時記錄警告且**絕不**在日誌印出 `ClientSecret`，不讓服務崩潰。

### 2.5 Facebook 品牌按鈕規範與前端整合（`member-web`）
- **`SocialLoginButtons.vue`**：
  - 遵守 Meta 官方品牌指南：套用 Facebook Blue **`#1877F2`** 底色、純白 **`#FFFFFF`** 文字與官方「f」SVG 標誌（「f」置於文案之前，Hover 微調為 **`#166FE5`**），維持清晰對比度與 disabled／loading 狀態。
  - 按鈕文案採 **「使用 Facebook 登入」**（與 Google／Microsoft／LINE／Apple 全站一致）。
- **其餘 `member-web` 同步更新**：
  - `apps/member-web/src/types/auth.ts`：`SocialProviderName` 新增 `'facebook'`。
  - `apps/member-web/src/components/SocialIdentityList.vue`：`NAMES` 新增 `facebook: 'Facebook'`。
  - `apps/member-web/src/components/SocialLoginNotice.vue`：`PROVIDER_NAMES` 新增 `facebook: 'Facebook'`。
  - `apps/member-web/src/composables/useLoginHistory.ts`：`LOGIN_METHODS` 新增 `facebook: 'Facebook'`。

### 2.6 API 契約與文件更新（API First）
- `docs/specs/identity-api-v1.yaml`：`SocialProvider` enum 與 `LoginAttempt.method` enum 加入 `facebook`（既有 `/api/v1/auth/external/{provider}/login`、`GET .../callback`、綁定與補填端點均由 `{provider}` 共用，無須新增端點）。
- 規格書與進度文件：建立 Facebook 社群登入專章規格（比照 `docs/specs/line-social-login-spec.md`），並於 `docs/specs/social-login-spec.md` 與 `docs/social-login-progress.md` 更新完成度與維運設定說明（含 `Social__Facebook__*` 環境變數與 Meta App Live Mode 靜態資料刪除指示網址提醒）。
- 產出物（`docs/specs/auth-platform-all-v1.yaml`、`docs/auth-platform-spec-guide.html`、圖表等）一律透過 `npm run docs:build` 重新產生，不手改。

## 3. 測試策略（行程內假提供者與 BDD）

### 3.1 新增獨立 `FakeFacebookProvider`（`tests/IdentityApi.Tests/Support/FakeFacebookProvider.cs`）
Facebook 是五家提供者中唯一無 `id_token` 與 OIDC Discovery 的純 OAuth 2.0 + UserInfo 提供者。新增獨立的 `FakeFacebookProvider : HttpMessageHandler`（保持 `FakeOidcProvider` 專注 OIDC）：
- 模擬 `/{version}/dialog/oauth`（產生授權碼並驗證 `client_id`、`redirect_uri`、`scope` 不含 `openid`/`profile`，支援同意或取消 `error=access_denied`）。
- 模擬 `/{version}/oauth/access_token`（驗證 `client_secret_post`、`code`、`redirect_uri`，**僅回傳 `access_token`、不回傳 `id_token`**）。
- 模擬 `/{version}/me`（驗證 `Authorization: Bearer <access_token>` Header、`fields` 查詢參數與小寫十六進位 `appsecret_proof` HMAC-SHA256，回傳 `{ id, name?, email? }` JSON；可模擬缺少 `email`、缺少 `name`、缺少 `id`、無效 `appsecret_proof` 或 Graph API `OAuthException` 400／401 錯誤）。

### 3.2 必測 BDD 情境（`tests/IdentityApi.Tests/Features/Social/`）
1. **設定註冊與 Fail-Closed**：有效 `ClientId`、`ClientSecret` 啟用 `facebook` 時提供者清單含 `facebook`、授權請求帶 `public_profile` 與 `email`（不含 `openid`／`profile`）；`GraphApiVersion` 格式無效或缺少 `ClientSecret` 時視同未啟用（端點回 404）。
2. **首次純 OAuth 2.0 登入（無 `id_token`＋`/me`＋`appsecret_proof`）**：驗證換票僅回 `access_token`、`/me` 帶 `Authorization: Bearer`、`fields=id,name,email` 與正確小寫 `appsecret_proof`、`id` 正確映射為 `ExternalIdentity.Subject`；自動建立無密碼會員且 **Email 標記為未驗證**，登入紀錄 `method` 為 `facebook`。
3. **回訪登入**：同 `(facebook, id)` 再次登入直接進入既有會員、更新 `LastLoginAt`；已啟用 2FA 時正常要求第二步（信任裝置規則不變）。
4. **Email 一律未驗證、永不自動綁定**：`/me` 回傳的 Email 與本站已驗證會員相同時，**不自動綁定**，導回 `social=link-required&provider=facebook`。
5. **補填 Email 流程（兩種成因）**：
   - `RequestEmail = true` 但使用者取消勾選 `email` 致 `/me` 未回傳 `email` → 導向補填 Email 流程並成功建立會員。
   - `RequestEmail = false` → 授權請求僅帶 `public_profile`、`/me` 僅請求 `fields=id,name` → 導向補填 Email 流程。
6. **缺 `name` fallback**：`/me` 未回傳 `name` 時，顯示名稱退回 Email `@` 前段（截斷 50 字元）。
7. **錯誤與異常處理**：使用者取消授權（`access_denied`）、Graph API `/me` 回傳 `OAuthException`（或 `appsecret_proof` 驗證失敗）、或 `/me` 缺少 `id` → 統一導回 `social=error&code=failed`，不回 500。
8. **綁定管理與安全規則回歸**：已登入會員手動綁定 Facebook、解除綁定（需密碼＋軟刪除，解除後登入得 `link-required`）、停權會員與 LDAP 員工擋下。

### 3.3 前端與完整回歸驗證
- `apps/member-web`：`vue-tsc -b` 與 `vite build` 通過。
- 併回前依專案規範執行完整測試：`dotnet test AuthPlatform.slnx -m:1`、隔離的 `npm run test:e2e`（涵蓋 Facebook 品牌按鈕呈現與登入頁整合）、`npm run docs:build` 與 `npm run check`。

## 4. 領域模型與 ADR 決策摘要

- **`GLOSSARY.md`**：不新增詞彙（ASID 與 `appsecret_proof` 屬 Facebook 實作細節），僅於 `External Identity` 說明範例補上 Facebook。
- **`docs/adr/0014-social-login-identity-and-linking.md`**：補充 Facebook 的架構決策（單一純 OAuth 2.0 靜態設定路徑取代寫死 `v16.0` 的 `AddFacebook`、`client_secret_post`＋OpenIddict `state`、以 `Authorization: Bearer` 搭配 `fields` 與小寫 HMAC-SHA256 `appsecret_proof` 呼叫 Graph API `/me` 並將 `id` 映射為 `sub`、Email 一律視為未驗證且永不自動綁定、`RequestEmail` 降級開關，以及本階段不實作 Meta 資料刪除／取消授權回呼之評估結論），不另立新 ADR。
