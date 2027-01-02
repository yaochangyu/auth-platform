# 想法單 #217：LINE 社群登入整合

> 來源：GitHub Issue #217（`💡 idea: LINE 社群登入整合`）
> 參考文件：`docs/social-login-progress.md`、`docs/specs/social-login-spec.md`、`docs/adr/0014-social-login-identity-and-linking.md`

## 1. 目標

依既有社群登入（Social Login）架構，在 Google 與 Microsoft 之後補齊第三家提供者 **LINE**（代碼 `line`）：

- 訪客可於會員登入頁透過 LINE Login（OpenID Connect v2.1）登入或自動建立無密碼會員（Passwordless Member）；拿不到可用 Email 時自動銜接既有補填 Email 流程。
- 既有會員可於會員中心綁定或解除綁定 LINE 外部身分（External Identity），維持既有二階段驗證（Second Factor）、信任裝置（Trusted Device）、登入紀錄（LoginAttempt）、停權擋下與員工限制。
- 維運可透過環境變數 `Social__Line__Enabled`、`Social__Line__ClientId`、`Social__Line__ClientSecret`（與選用 `Social__Line__Issuer`）獨立開關 LINE 登入。
- 完成 OpenAPI 規格（`docs/specs/identity-api-v1.yaml`）、功能規格（`docs/specs/social-login-spec.md`）、進度文件（`docs/social-login-progress.md`）與前端 `member-web` 的按鈕、提示、綁定管理與登入紀錄顯示，並補齊 BDD 整合測試與相關 E2E／建置驗證。

## 2. 不做什麼（Out of Scope）

- 不重做或變更 ADR 0014 已定之核心社群登入規則（身分以 `(Provider, sub)` 為準、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set` 等）。
- 不實作 Apple 或 Facebook 社群登入（後續階段）。
- 不呼叫 LINE Messaging API、不串接「加入好友（`bot_prompt`）」或讀取 LINE 好友／頭像圖片儲存至本站。
- 不實作開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入（仍共用會員登入）。
- 不在自動化測試中連向真實的 LINE 伺服器；LINE Developers Console 帳號申請與 Email 權限審核屬維運部署作業，不在本次程式碼範圍。
- 不變更員工（Employee，LDAP 密碼來源）禁止使用社群登入的規則。

## 3. 已查證之技術事實

1. **OpenIddict 7.5.0 無內建 LINE 整合**：查驗專案實際引用之 `OpenIddict.Client.WebIntegration` 7.5.0，並無 `AddLine` 或內建 LINE 提供者（僅有 `AddLinear`）。因此 LINE 須以通用 OIDC `OpenIddictClientRegistration` 註冊（與 Google 相同，不另裝第三方套件）。
2. **LINE OIDC Discovery 與 `id_token` 簽章演算法差異**：
   - 實測 `https://access.line.me/.well-known/openid-configuration`：
     - `issuer`：`https://access.line.me`（無尾斜線）
     - `authorization_endpoint`：`https://access.line.me/oauth2/v2.1/authorize`
     - `token_endpoint`：`https://api.line.me/oauth2/v2.1/token`
     - `jwks_uri`：`https://api.line.me/oauth2/v2.1/certs`
     - `id_token_signing_alg_values_supported`：`["ES256"]`
     - `code_challenge_methods_supported`：`["S256"]`
     - `scopes_supported`：`["openid", "profile", "email"]`
   - **關鍵特性**：LINE Token 端點預設以 `HS256`（Channel Secret 對稱金鑰）簽發 `id_token`，但 Discovery 的 `jwks_uri` 只公開 `ES256` 公鑰。唯有在 Token 請求表單附帶 `id_token_key_type=JWK` 時，LINE 才會改以 `ES256` 簽發 `id_token`，讓標準 OIDC Client 直接以 `jwks_uri` 驗簽。
3. **LINE `id_token` 不含 `email_verified` claim**：
   - LINE Login 官方文件載明 `id_token` payload 包含 `iss`、`sub`、`aud`、`exp`、`iat`、`nonce`、`amr`、`name`、`picture`、`email`（需於 LINE Developers Console 通過 Email 權限審核且用戶授權 `email` scope 且帳號有設 Email 才存在），**沒有 `email_verified` 欄位**。
   - 現有 `ExternalAuthController.Callback` 判定已驗證 Email 的條件為 `provider.TrustsEmailVerified && bool.TryParse(email_verified, out var v) && v`。
4. **LINE 品牌按鈕規範**：
   - 官方 LINE Login 按鈕設計規範指定：主色底色 `#06C755`（LINE Green）、文字與圖示 `#FFFFFF`、圖示與文字間分隔線 `#000000` 8% 透明度、Hover 疊加 `#000000` 10% 透明度、Press 疊加 `#000000` 30% 透明度。
   - 現有 `SocialLoginButtons.vue` 將所有按鈕統一套用白底外框樣式（Google 與 Microsoft 皆適用白底），加入 LINE 後須支援提供者個別樣式。
5. **既有程式碼盤點**：
   - 後端：`apps/identity-api/Social/SocialProviders.cs`（`DefaultIssuers`、`EmailVerifiedTrusted`、OpenIddict 註冊與事件處理）、`docs/specs/identity-api-v1.yaml`（`SocialProvider` enum 與 `LoginAttempt.method` enum）。
   - 前端：`apps/member-web/src/types/auth.ts`（`SocialProviderName`）、`SocialLoginButtons.vue`、`SocialIdentityList.vue`（`NAMES`）、`SocialLoginNotice.vue`（`PROVIDER_NAMES`）、`composables/useLoginHistory.ts`（`LOGIN_METHODS`）。
   - 測試：`tests/IdentityApi.Tests/Support/FakeOidcProvider.cs`（目前只簽 `RS256`、未檢查 `id_token_key_type`）、`tests/IdentityApi.Tests/Features/Social/`、`e2e/`。

## 4. 假設與待決項目（供 `/grill-with-docs` 對齊）

1. **`id_token` 簽章演算法與 OpenIddict 註冊方式**：
   - 假設採用通用 OIDC `OpenIddictClientRegistration`（`Issuer = https://access.line.me`），並於 OpenIddict Client 的 `PrepareTokenRequestContext` 事件中僅針對 LINE 補上 `id_token_key_type=JWK`，統一走非對稱 `ES256`＋JWKS 驗簽（不改用 `HS256` 塞對稱金鑰，亦不額外呼叫 LINE Verify API）。
2. **Email 信任策略**：
   - 假設比照 Microsoft：LINE **不列入** `EmailVerifiedTrusted`（`TrustsEmailVerified = false`），理由是 LINE `id_token` 不提供 `email_verified` claim，不應以「有回傳 `email`」推定已驗證；因此 LINE 永不自動綁定同 Email 既有會員（一律導 `link-required`），新會員若有 Email 則建立無密碼會員並標記 Email 未驗證，無 Email（未申請權限或用戶未設信箱）則走既有補填 Email 流程。
3. **授權 Scope 策略**：
   - 假設維持與 Google／Microsoft 一致的 `openid`、`email`、`profile`；即使 Channel 未申請 Email 權限或使用者取消勾選 Email，LINE 仍可核發不含 `email` claim 的 `id_token`，並自然走補填 Email 流程（或需確認是否需要設定開關控制 `email` scope）。
4. **LINE 品牌按鈕規範與文案**：
   - 假設於 `SocialLoginButtons.vue` 為 LINE 套用 `#06C755` 綠底、白字、官方 LINE 對話泡泡 SVG 圖示、8% 黑分隔線與 Hover 10%／Active 30% 黑遮罩；按鈕文字比照 Google／Microsoft 使用「使用 LINE 登入」。
5. **假提供者（`FakeOidcProvider`）測試方式**：
   - 假設擴充 `FakeOidcProvider` 支援可設定簽章演算法（`RS256` 預設，LINE 測試可切 `ES256` 並於 JWKS 回傳 EC P-256 公鑰）及可選檢核 token 請求是否帶 `id_token_key_type=JWK`、以及可省略 `email_verified` claim，讓 LINE 的 BDD 測試走完整真實簽章驗證，且不破壞既有 Google／Microsoft 測試。
6. **文件與 ADR**：
   - 假設更新 `docs/adr/0014-social-login-identity-and-linking.md`（補充 LINE 的 Email 信任與 `id_token_key_type=JWK` 決策）或視架構影響決定是否另立 ADR，並評估是否需要新增 `GLOSSARY.md` 詞彙。
