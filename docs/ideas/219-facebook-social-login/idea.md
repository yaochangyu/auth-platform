# 想法單 #219：Facebook 社群登入整合

> 來源：GitHub Issue #219（`💡 idea: Facebook 社群登入整合`）
> 參考文件：`docs/social-login-progress.md`、`docs/specs/social-login-spec.md`、`docs/adr/0014-social-login-identity-and-linking.md`

## 1. 目標

依既有社群登入（Social Login）架構，補齊五家規劃中的最後一家提供者 **Facebook（Facebook Login）**（提供者代碼 `facebook`）：

- 訪客可於會員登入頁透過 Facebook 登入或自動建立無密碼會員（Passwordless Member）；拿不到可用 Email（例如使用者以手機註冊 Facebook、未授權 `email` 權限，或應用尚未通過進階存取審核）時自動銜接既有補填 Email 流程。
- 既有會員可於會員中心綁定或解除綁定 Facebook 外部身分（External Identity），完整維持既有二階段驗證（Second Factor）、信任裝置（Trusted Device）、登入紀錄（LoginAttempt）、停權擋下與員工（Employee）禁用規則。
- 處理 Facebook 特有的整合與安全特性：純 OAuth 2.0 授權碼流程（無標準 OIDC Discovery 與 `id_token`，改呼叫 Graph API `/me` 取得 `id`、`name`、`email`）、`appsecret_proof` 安全簽章、Email 不穩定且無 `email_verified` 一律視為未驗證、`RequestEmail` 與 scope／fields 設定、Facebook 品牌按鈕規範，以及評估 Meta 資料刪除回呼（Data Deletion Callback）與取消授權回呼（Deauthorize Callback）。
- 維運可透過環境變數（`Social__Facebook__*`）獨立開關 Facebook 登入並注入憑證，不進版本控管。
- 完成規格更新（OpenAPI `docs/specs/identity-api-v1.yaml`、功能規格與 `docs/social-login-progress.md`）、前端 `member-web` 支援與 BDD／E2E 測試規劃。

## 2. 不做什麼（Out of Scope）

- 不重做或變更 ADR 0014 已定之核心社群登入規則（身分以 `(Provider, sub)` 為準、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set`、2FA 與信任裝置規則、員工禁止社群登入）。
- 不實作 Facebook SDK 前端 JavaScript 登入或原生行動端 Facebook Limited Login（OIDC）；本階段維持與 Google／Microsoft／LINE／Apple 一致的後端 OAuth 2.0 授權碼導轉流程。
- 不存取 Facebook Graph API 的非基本資料（如大頭貼持久化、好友名單、貼文等），亦不保存 Facebook Access Token。
- 不實作開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入（仍共用會員登入）。
- 不在自動化測試中連向真實 Meta／Facebook 伺服器；Meta for Developers 建立應用程式、企業驗證（Business Verification）與 App Review（進階存取權限審核）屬維運部署作業，不在本次程式碼範圍。

## 3. 已查證之技術事實

1. **Facebook Web Login 為純 OAuth 2.0（非 OIDC），無 `id_token` 與標準 Discovery**：
   - Facebook 網頁登入（手動建立登入流程）不提供標準 `/.well-known/openid-configuration` 與 `id_token`（OIDC 僅限 iOS Limited Login）。
   - 授權碼換取 Access Token 後，必須呼叫 Graph API `/me?fields=id,name,email` 取得使用者資料：
     - `id`：App-Scoped User ID（ASID），僅在同一 Meta App 下穩定唯一，作為本平台 `ExternalIdentity.Subject`（`sub`）。
     - `name`：使用者全名（由 `public_profile` 提供）。
     - `email`：選用欄位（須請求 `email` scope 且使用者同意、且帳號有主要 Email 才會回傳）。
   - **無 `email_verified` 欄位**：Graph API `/me` 不提供 `email_verified`；Facebook 帳號可能以手機註冊（完全沒有 Email），或使用者可隨時修改／取消授權 Email。
2. **OpenIddict 7.5.0 內建 `AddFacebook` 的限制**：
   - 查驗專案引用之 `OpenIddict.Client.WebIntegration` 7.5.0（`OpenIddict.Client.WebIntegration.dll` 與 XML 文件）：
     - 雖內建 `UseWebProviders().AddFacebook(...)`（支援 `AddScopes`、`AddFields`），但其內建端點寫死為 **`v16.0`**：
       - 授權端點：`https://www.facebook.com/v16.0/dialog/oauth`
       - Token 端點：`https://graph.facebook.com/v16.0/oauth/access_token`
       - UserInfo 端點：`https://graph.facebook.com/v16.0/me`
     - Meta Graph API `v16.0` 已於 **2025-05-14 淘汰（sunset）**；繼續指向已淘汰版本會被 Meta 強制升級至最舊支援版本，產生不可控行為。
     - `OpenIddictClientWebIntegrationBuilder.Facebook` 亦無 `SetIssuer` 或 `SetGraphApiVersion` API 可直接覆寫端點版本或指向測試假端點。
   - 另一方面，`OpenIddict.Client` 7.5.0 本身支援純 OAuth 2.0 註冊（在 `OpenIddictClientRegistration` 顯式設定靜態 `Configuration`：`AuthorizationEndpoint`、`TokenEndpoint`、`UserInfoEndpoint`，無需 OIDC Discovery 亦無需 `id_token`），並內建 state／PKCE／correlation cookie 防護與 `UserInfo` 請求／回應事件管線（`PrepareUserInfoRequestContext`、`HandleUserInfoResponseContext` 等）。
3. **`ExternalAuthController.Callback` 與 `id` → `sub` 對應**：
   - 現有 `apps/identity-api/Controllers/ExternalAuthController.cs` 讀取 `principal.FindFirstValue(Claims.Subject)`（即 `"sub"`）、`Claims.Email`（`"email"`）、`Claims.Name`（`"name"`）。
   - Facebook Graph API `/me` 回傳的是 JSON 鍵 `"id"` 而非 `"sub"`；若未在 OpenIddict Client 事件中將 `"id"` 映射為 `Claims.Subject`，`ExternalAuthController.Callback` 會因 `subject` 為空而直接判定失敗（`code=failed`）。
4. **`appsecret_proof` 伺服器端安全要求**：
   - 若 Meta App 後台開啟「Require App Secret（要求應用程式密鑰）」安全設定（正式環境常見建議），所有伺服器對 Graph API `/me` 的呼叫皆必須附帶 `appsecret_proof = lowercase_hex(HMAC-SHA256(key: ClientSecret, message: access_token))`，否則 Graph API 會拒絕請求。
5. **Meta 平台合規要求：資料刪除回呼與取消授權回呼**：
   - Meta App 上線（Live Mode）要求填寫「資料刪除指示網址（Data Deletion Instructions URL）」**或**「資料刪除回呼網址（Data Deletion Callback URL）」（兩者擇一即可通過審查）；另有選用的「取消授權回呼網址（Deauthorize Callback URL）」。
   - 若採回呼模式，Meta 會以 `POST` 傳送 `signed_request`（`base64url(HMAC-SHA256).base64url(payload_json)`，內含 `user_id`），資料刪除回呼須回傳 JSON `{ "url": "...", "confirmation_code": "..." }`。
6. **Facebook 品牌按鈕規範**：
   - Meta 官方品牌指南：標準主按鈕底色為 Facebook Blue **`#1877F2`**、文字與官方「f」標誌為純白 **`#FFFFFF`**；「f」標誌須置於文案之前，不可取代文字。
   - 現有 `SocialLoginButtons.vue` 僅支援白底按鈕（LINE／Apple 提案已規劃支援各家專屬樣式）。
7. **既有程式碼盤點**：
   - 後端：`apps/identity-api/Social/SocialProviders.cs`、`apps/identity-api/Controllers/ExternalAuthController.cs`、`apps/identity-api/Handlers/SocialLoginHandler.cs`、`docs/specs/identity-api-v1.yaml`。
   - 前端：`apps/member-web/src/types/auth.ts`、`SocialLoginButtons.vue`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`composables/useLoginHistory.ts`。
   - 測試：`tests/IdentityApi.Tests/Support/FakeOidcProvider.cs`、`tests/IdentityApi.Tests/Features/Social/`、`e2e/`。

## 4. 假設與待決項目（供 `/grill-with-docs` 對齊）

1. **OpenIddict 整合方式（內建 `AddFacebook` vs 通用 OAuth 2.0 單一路徑）**：
   - 假設**不採用**寫死已淘汰 `v16.0` 且難以覆寫測試端點的 `UseWebProviders().AddFacebook(...)`，改採**單一實作路徑**：以通用 OAuth 2.0 `OpenIddictClientRegistration` 搭配靜態 `OpenIddictConfiguration`（授權、Token、UserInfo 三個端點，支援可設定之 Graph API 版本或測試覆寫 `Issuer`），並透過 OpenIddict Client 事件附加 `fields`、`appsecret_proof` 與將 `/me` 回傳的 `id` 映射為 `Claims.Subject`。正式與 BDD 測試走同一條程式碼路徑，不引入額外第三方 OAuth 套件。
2. **無 `id_token` 與 Graph API `/me` 欄位、版本與 `appsecret_proof`**：
   - 假設預設 Graph API 版本可由設定 `Social:Facebook:GraphApiVersion` 指定（例如預設現行穩定版 `v22.0` 或最新穩定版），避免寫死過期版本；UserInfo 端點請求 `fields=id,name,email`（當 `RequestEmail=false` 時僅請求 `fields=id,name`），並一律附帶 `appsecret_proof`（HMAC-SHA256）。
3. **Email 信任策略**：
   - 假設比照 Microsoft 與 LINE：Facebook **不列入** `EmailVerifiedTrusted`（`TrustsEmailVerified = false`），Email 一律視為未驗證、**永不自動綁定**同 Email 既有會員（碰撞時一律導回 `social=link-required&provider=facebook`）；無對應會員且有合法 Email 時建立無密碼會員並標記 Email 未驗證；無可用 Email 時走既有補填 Email 流程。
4. **`RequestEmail` 與 Scope 設定**：
   - 假設比照 LINE 提供 `Social:Facebook:RequestEmail`（預設 `true`）：
     - `true` 時請求 `public_profile`、`email`（UserInfo 請求 `id,name,email`）；
     - `false` 時僅請求 `public_profile`（UserInfo 請求 `id,name`），供尚未完成 Meta `email` 權限設定或審核的環境降級使用，此時所有首次 Facebook 登入自然走既有補填 Email 流程。
5. **設定契約與 Fail-Closed 行為**：
   - 假設設定節為 `Social:Facebook`（環境變數 `Social__Facebook__Enabled`、`ClientId`、`ClientSecret`，選用 `RequestEmail`、`GraphApiVersion`、`Issuer`）。未啟用或缺 `ClientId`／`ClientSecret` 時視同未啟用（不進提供者清單、端點回 404）。
6. **資料刪除回呼（Data Deletion Callback）與取消授權回呼（Deauthorize Callback）評估**：
   - 需決策本階段做法：
     - (A) 本階段**不實作** Meta 回呼端點（比照 Apple S2S Notification 決策）：Meta App Live Mode 允許以靜態「資料刪除指示頁（Data Deletion Instructions URL）」取代回呼端點；若未來需要自動處理 Meta 端刪除／撤銷事件（例如解析 `signed_request` 並軟刪除對應 `ExternalIdentity`），另開獨立工單實作。
     - (B) 本階段納入「資料刪除回呼」或「取消授權回呼」端點（驗證 `signed_request` HMAC-SHA256，軟刪除該 `(facebook, user_id)` 之 `ExternalIdentity` 並回傳確認碼與狀態頁網址）。
7. **Facebook 品牌按鈕規範與文案**：
   - 假設於 `SocialLoginButtons.vue` 套用 Facebook 品牌色 **`#1877F2`** 藍底、純白文字與官方「f」標誌 SVG（Hover 微調為 `#166FE5`）；文案需確認要採全站一致的「使用 Facebook 登入」或 Meta 建議的「以 Facebook 帳號繼續」。
8. **測試接縫（`FakeOidcProvider` 擴充 vs 獨立假 Facebook 端點）**：
   - 假設需決定在 `tests/IdentityApi.Tests/Support/` 中是擴充既有 `FakeOidcProvider`（或新增輕量 `FakeFacebookProvider : HttpMessageHandler`），模擬純 OAuth 2.0 授權碼交換（**不回傳 `id_token`**）、驗證 `/me` 請求的 `Bearer`／`access_token`、`fields` 與 `appsecret_proof`（HMAC-SHA256），並回傳 `{ id, name, email? }` JSON，以確保純 OAuth 2.0 ＋ UserInfo ＋ `id`→`sub` 映射走完整真實 HTTP 流程。
9. **文件與 ADR 範圍**：
   - 假設補充 `docs/adr/0014-social-login-identity-and-linking.md` 記錄 Facebook 特有架構決策（純 OAuth 2.0 單一路徑取代寫死 `v16.0` 的 `AddFacebook`、`appsecret_proof`、Email 一律視為未驗證、`RequestEmail` 降級與資料刪除回呼評估），並確認 `GLOSSARY.md` 是否需新增詞彙（或僅於 `External Identity` 範例補上 Facebook）。
