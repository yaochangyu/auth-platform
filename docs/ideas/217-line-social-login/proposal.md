# 提案書：#217 LINE 社群登入整合

> 對應想法單：GitHub Issue #217（[idea.md](./idea.md)）
> 對齊方式：`/grill-with-docs`（兩輪設計樹盤問完成收斂，無未決分歧）
> 領域文件同步：`docs/adr/0014-social-login-identity-and-linking.md`（已補充 LINE 決策）、`GLOSSARY.md`（不新增詞彙，僅於 `External Identity` 範例補上 LINE）

## 1. 目標與範圍

在既有社群登入（Social Login）架構下新增第三家提供者 **LINE**（提供者代碼 `line`），支援訪客以 LINE 登入與自動建立無密碼會員（Passwordless Member）、無 Email 時走補填流程，以及既有會員於會員中心綁定／解除綁定 LINE 外部身分（External Identity）。

**不在範圍內（Out of Scope）**：
- 不變更 ADR 0014 已定之核心社群登入規則（`(Provider, sub)` 識別、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set`、2FA 與信任裝置規則、員工禁止社群登入）。
- 不實作 Apple、Facebook、LINE Messaging API、`bot_prompt` 加好友、頭像儲存、或開發者／管理後台專屬社群登入。
- 自動化測試不連向真實 LINE 伺服器；LINE Developers Console 申請與 Email 權限審核屬維運部署作業。

## 2. 已定設計決策

### 2.1 OpenIddict 註冊與 `id_token` 簽章演算法（`ES256` + JWKS）
- **註冊方式**：`OpenIddict.Client.WebIntegration` 7.5.0 無內建 LINE 提供者，因此以通用 OIDC `OpenIddictClientRegistration` 註冊，預設 Issuer 為 `https://access.line.me`（無尾斜線，對齊 LINE Discovery），回呼路徑為 `/api/v1/auth/external/line/callback`。不另裝第三方 OAuth 套件。
- **強制 `ES256`＋JWKS 驗簽**：LINE Token 端點預設以 `HS256`（Channel Secret）簽發 `id_token`，但 Discovery（`https://access.line.me/.well-known/openid-configuration`）僅宣告 `id_token_signing_alg_values_supported: ["ES256"]` 與 `jwks_uri`。因此於 OpenIddict Client 的 `PrepareTokenRequestContext` 事件中，**依提供者名稱（`line`）判斷**（不寫死比對正式 Issuer URL，確保測試環境替換 `Social__Line__Issuer` 時行為一致），於 Token 請求表單注入 `id_token_key_type=JWK`，使 LINE 回傳 `ES256` 簽章的 `id_token` 並統一走標準 JWKS 非對稱驗簽。

### 2.2 Email 信任策略與自動綁定規則
- **比照 Microsoft，一律視為未驗證**：LINE `id_token` payload 不含 `email_verified` claim。依 ADR 0014 安全原則，LINE **不列入** `EmailVerifiedTrusted`（`TrustsEmailVerified = false`），絕不以「有回傳 `email`」推定已驗證。
- **行為分支（完全沿用既有 `ExternalAuthController` 與 `SocialLoginHandler`）**：
  - 既有 `(line, sub)`：直接登入（仍受停權、2FA、信任裝置與員工規則約束）。
  - 首次登入且 LINE 回傳 Email：
    - 若本站已有同 Email 會員（含 `Active`、`Pending`、`Suspended` 或 LDAP 員工，不分大小寫）：**永不自動綁定**，依既有分支處理（回 `link-required` 或對應拒絕結果，不為 LINE 特製例外）。
    - 若本站無同 Email 會員：自動建立無密碼會員（Passwordless Member），並將 Email 標記為**未驗證**。
  - 首次登入但無可用 Email（未帶 `email` claim、格式不合法或超過 254 字元）：導向既有補填 Email 流程（15 分鐘單次票證＋瀏覽器 HttpOnly Cookie＋Email 驗證碼）。

### 2.3 授權 Scope 與 `Social__Line__RequestEmail` 開關
- LINE Login Channel 若尚未於 LINE Developers Console 核准 Email address permission，授權請求帶 `email` scope 會觸發 `invalid_scope` 阻斷登入。
- 因此於 `Social:Line` 新增選用布林設定 **`RequestEmail`**（環境變數 `Social__Line__RequestEmail`，預設 `true`）：
  - `true`（預設）：請求 `openid`、`email`、`profile`（適用已核准 Email 權限之 Channel；若使用者於同意畫面取消勾選或帳號未設 Email，仍可收到不含 `email` 的 `id_token` 並銜接補填流程）。
  - `false`：僅請求 `openid`、`profile`，讓尚未核准 Email 權限的測試／新 Channel 環境平滑降級，所有新用戶一律走補填 Email 流程，不會被 `invalid_scope` 阻斷。
- 其餘設定比照既有提供者：`Social__Line__Enabled`、`Social__Line__ClientId`、`Social__Line__ClientSecret`、`Social__Line__Issuer`（選用，供測試覆寫）。

### 2.4 LINE 品牌按鈕視覺規範與前端整合
- **`SocialLoginButtons.vue`**：改為支援依提供者套用專屬品牌樣式與 SVG 圖示。LINE 按鈕遵守 LINE Login 官方設計規範：
  - 底色 `#06C755`（LINE Green）、官方 LINE 對話泡泡 SVG 圖示與文字皆為 `#FFFFFF`、圖示與文字間分隔線為 `#000000` 8% 透明度。
  - Hover 疊加 `#000000` 10% 透明度遮罩；Press（`:active`）疊加 `#000000` 30% 透明度遮罩。
  - 確保 loading／disabled 狀態下在 `#06C755` 綠底（或規範之停用樣式）上具備清晰視覺對比度與可辨識性。
  - 按鈕文字採用「使用 LINE 登入」（與 Google／Microsoft 一致）。
- **其餘 `member-web` 同步更新**：
  - `apps/member-web/src/types/auth.ts`：`SocialProviderName` 新增 `'line'`。
  - `apps/member-web/src/components/SocialIdentityList.vue`：`NAMES` 新增 `line: 'LINE'`。
  - `apps/member-web/src/components/SocialLoginNotice.vue`：`PROVIDER_NAMES` 新增 `line: 'LINE'`。
  - `apps/member-web/src/composables/useLoginHistory.ts`：`LOGIN_METHODS` 新增 `line: 'LINE'`。

### 2.5 API 契約與文件更新（API First）
- `docs/specs/identity-api-v1.yaml`：`SocialProvider` enum 與 `LoginAttempt.method` enum 加入 `line`，並更新相關說明。
- `docs/specs/social-login-spec.md`：補充 LINE 提供者規格（含 `id_token_key_type=JWK`、Email 一律視為未驗證、`Social__Line__RequestEmail` 預設值 `true` 與設為 `false` 的適用情境、LINE 品牌按鈕規範）。
- `docs/social-login-progress.md`：於實作完成後更新 LINE 狀態與 `Social__Line__RequestEmail` 設定說明。
- 產出物（`docs/specs/auth-platform-all-v1.yaml`、`docs/auth-platform-spec-guide.html` 等）一律於規格更新後透過 `npm run docs:build` 重新產生，不手改。

## 3. 測試策略（行程內假提供者與 BDD）

### 3.1 擴充 `FakeOidcProvider`（`tests/IdentityApi.Tests/Support/FakeOidcProvider.cs`）
不破既有的 Google／Microsoft 測試（預設維持 `RS256`、帶 `email_verified`），新增可選設定供 LINE 情境使用：
- **簽章演算法可切換**：支援 `ES256`（ECDSA P-256 金鑰），於 `/.well-known/openid-configuration` 宣告 `ES256`，於 `/jwks` 回傳對應 EC JWK 公鑰，並以 `ES256` 簽發 `id_token`。
- **檢核 `id_token_key_type=JWK`**：可設定要求 `/token` 表單必須包含 `id_token_key_type=JWK`（未帶時模擬 LINE 改用 `HS256` 簽發或拒絕，驗證 OpenIddict 確實有送出該參數）。
- **可省略 `email_verified` claim**：模擬 LINE 真實 `id_token` payload 不含 `email_verified` 欄位的情境。

### 3.2 必測 BDD 情境（`tests/IdentityApi.Tests/Features/Social/`）
1. **預設端點註冊驗證**：只填 `ClientId`／`ClientSecret` 啟用 `line` 時，主機可啟動、提供者清單包含 `line`，註冊之 Issuer 為 `https://access.line.me`、回呼為 `/api/v1/auth/external/line/callback`，預設 scope 含 `openid`、`email`、`profile`。
2. **LINE `ES256` + `id_token_key_type=JWK` 首次登入（有 Email、無 `email_verified`）**：驗證 token 請求有帶 `id_token_key_type=JWK`、`ES256` 驗簽成功、自動建立無密碼會員且 Email 標記為未驗證、登入紀錄 `method` 為 `line`。
3. **LINE 同 Email 既有會員不自動綁定**：即使本站既有會員 Email 已驗證，以 LINE 首次登入（回傳相同 Email、無 `email_verified`）仍導回 `social=link-required&provider=line`，不自動綁定。
4. **LINE 無可用 Email（或格式不合法）走補填流程**：LINE `id_token` 不含 `email`（或格式不合法）時導向 `social=email-required`，完成驗證碼驗證後建立會員並登入。
5. **`Social__Line__RequestEmail=false` 降級模式**：導向授權端點的 `scope` 只含 `openid` 與 `profile`（不含 `email`），且後續正常銜接補填 Email 流程。
6. **綁定、解除綁定與安全回歸**：既有會員綁定／解除 LINE 外部身分、停權會員或 LDAP 員工帳號受既有規則擋下。

### 3.3 前端與完整回歸驗證
- `apps/member-web`：`vue-tsc -b` 與 `vite build` 通過。
- 併回前依專案規範執行完整測試：`dotnet test AuthPlatform.slnx -m:1`、隔離的 `npm run test:e2e`、`npm run docs:build` 與 `npm run check`。

## 4. 領域模型與 ADR 決策摘要

- **`GLOSSARY.md`**：不新增詞彙（本次未引入新領域概念），僅於 `External Identity` 說明範例補上 LINE。
- **`docs/adr/0014-social-login-identity-and-linking.md`**：於第 2 點與第 3 點補充 LINE 的 OpenIddict 註冊方式（通用 OIDC＋`PrepareTokenRequestContext` 注入 `id_token_key_type=JWK` 走 `ES256`/JWKS）與 Email 信任決策（因無 `email_verified` claim，比照 Microsoft 一律視為未驗證、永不自動綁定），不另立新 ADR。
