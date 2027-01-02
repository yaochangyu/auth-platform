# 想法單 #218：Apple 社群登入整合

> 來源：GitHub Issue #218（`💡 idea: Apple 社群登入整合`）
> 參考文件：`docs/social-login-progress.md`、`docs/specs/social-login-spec.md`、`docs/specs/line-social-login-spec.md`、`docs/adr/0014-social-login-identity-and-linking.md`

## 1. 目標

依既有社群登入（Social Login）架構，補齊社群登入提供者 **Apple（Sign in with Apple）**（提供者代碼 `apple`）：

- 訪客可於會員登入頁透過 Sign in with Apple 登入或自動建立無密碼會員（Passwordless Member）；拿不到可用 Email 時銜接既有補填 Email 流程。
- 既有會員可於會員中心綁定或解除綁定 Apple 外部身分（External Identity），完整維持既有二階段驗證（Second Factor）、信任裝置（Trusted Device）、登入紀錄（LoginAttempt）、停權擋下與員工（Employee）禁用規則。
- 處理 Apple 特有的整合與安全機制：ES256 `client_secret` JWT 動態簽發與私鑰設定、`response_mode=form_post` 跨站回呼與 `SameSite=Lax` Cookie 相容性、僅首次授權回傳姓名、Hide My Email（Private Relay Email）與 `email_verified` 信任策略、Apple 官方品牌按鈕規範，以及評估 Apple Server-to-Server Notification（提供者端帳號刪除／授權撤銷通知）。
- 維運可透過環境變數（`Social__Apple__*`）獨立開關 Apple 登入並安全注入憑證，不進版本控管。
- 完成規格更新（OpenAPI `docs/specs/identity-api-v1.yaml`、功能規格與進度文件）、前端 `member-web` 支援與 BDD／E2E 測試規劃。

## 2. 不做什麼（Out of Scope）

- 不重做或變更 ADR 0014 已定之核心社群登入規則（身分以 `(Provider, sub)` 為準、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set`、員工禁用社群登入）。
- 不實作 Facebook 社群登入（後續階段）。
- 不實作原生 iOS App 的 `ASAuthorizationAppleIDProvider` 原生 Token 直接交換端點（本階段為瀏覽器 OIDC 網頁登入流程；原生 App 仍走平台 OAuth 授權流程經會員登入頁）。
- 不實作開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入（仍共用會員登入）。
- 不在自動化測試中連向真實 Apple 伺服器；Apple Developer Program 申請 Services ID、Key（`.p8`）與 SPF/DKIM 寄信網域註冊（Sign in with Apple for Email Communication）屬維運部署作業，不在本次程式碼範圍。

## 3. 已查證之技術事實

1. **OpenIddict 7.5.0 內建 Apple 整合（`OpenIddict.Client.WebIntegration`）**：
   - 查驗專案引用之 `OpenIddict.AspNetCore` 7.5.0 所帶入的 `OpenIddict.Client.WebIntegration.dll`，已內建 `options.UseWebProviders().AddApple(...)`。
   - `AddApple` 支援 `SetClientId`、`SetTeamId`、`SetSigningKey(ECDsaSecurityKey / string / ReadOnlySpan<char>)`、`SetRedirectUri`、`AddScopes`、`AddResponseModes`，預設 `ProviderName = "Apple"`、Issuer 為 `https://appleid.apple.com`，並內建以 TeamId＋KeyId＋ES256 私鑰動態簽發 `client_secret` JWT，以及支援 `form_post` 與解析首次授權表單中的 `firstName` / `lastName`。
2. **Apple OIDC Discovery 實測（`https://appleid.apple.com/.well-known/openid-configuration`）**：
   - `issuer`：`https://appleid.apple.com`
   - `authorization_endpoint`：`https://appleid.apple.com/auth/authorize`
   - `token_endpoint`：`https://appleid.apple.com/auth/token`
   - `revocation_endpoint`：`https://appleid.apple.com/auth/revoke`
   - `jwks_uri`：`https://appleid.apple.com/auth/keys`
   - `id_token_signing_alg_values_supported`：`["RS256"]`
   - `scopes_supported`：`["openid", "email", "name"]`（注意：是 `name`，不是一般 OIDC 的 `profile`！）
   - `response_modes_supported`：`["query", "fragment", "form_post"]`
   - `claims_supported`：`aud`, `email`, `email_verified`, `exp`, `iat`, `is_private_email`, `iss`, `nonce`, `nonce_supported`, `real_user_status`, `sub`, `transfer_sub`（**不含 `name`、`given_name`、`family_name`**）。
3. **Apple `response_mode=form_post` 與跨站 Cookie `SameSite=Lax` 問題**：
   - Apple 規範：只要授權請求的 `scope` 包含 `name` 或 `email`，就**強制要求 `response_mode=form_post`**（跨站 `POST` 表單送回回呼端點），否則 Apple 會拒絕請求。
   - 現有 `ExternalAuthController.Callback` 目前僅標註 `[HttpGet("{provider}/callback")]`，**尚未接受 `POST`**。
   - 現有 `.AspNetCore.Cookies`（Session Cookie，見 `Program.cs`）與 `TrustedDeviceCookie`（見 `Security/TrustedDeviceCookie.cs`）皆設為 **`SameSite = SameSiteMode.Lax`**。瀏覽器發送跨站 `POST`（`appleid.apple.com` → `identity-api`）時**不會攜帶 `SameSite=Lax` Cookie**，這將直接導致：
     - **綁定流程失敗**：`Callback` 呼叫 `HttpContext.AuthenticateAsync(CookieAuthenticationDefaults.AuthenticationScheme)` 讀不到目前登入會員的 Session Cookie，永遠導向 `code=failed`。
     - **信任裝置失效**：`Callback` 讀不到 `Request.Cookies[TrustedDeviceCookie.Name]`，已信任裝置仍被迫重做 2FA。
   - OpenIddict Client 的 Correlation Cookie（`OpenIddictClientAspNetCoreOptions.CookieBuilder`）預設 `SameSite=None`；HTTPS 下跨站 `POST` 可正常送出，但純 HTTP 測試／本機環境須留意瀏覽器或測試客戶端行為。
4. **僅首次授權回傳姓名**：
   - Apple 的 `id_token` 不含姓名；只有在**首次授權**時，`form_post` 表單會附帶 `user` JSON 欄位（`{"name":{"firstName":"...","lastName":"..."},"email":"..."}`）。
   - 現有 `ExternalAuthController.Callback` 僅讀取 `principal.FindFirstValue(Claims.Name)`；若 OpenIddict 僅將 `firstName`／`lastName` 寫入 `Claims.GivenName`／`Claims.FamilyName`，未做 fallback 組合時會遺失姓名並退回 Email `@` 前綴（若為 Private Relay 會變成亂碼字串）。
5. **Private Relay Email 與 `email_verified`**：
   - Apple 允許使用者在授權畫面選擇「隱藏我的電子郵件（Hide My Email）」，此時 `email` 為 `<random>@privaterelay.appleid.com` 且 `is_private_email` 為 `true`（可能為字串 `"true"` 或布林 `true`）。
   - Apple 的 `email_verified` 也可能以字串 `"true"` 或布林 `true` 呈現（C# `bool.TryParse` 可解析兩者）。
   - Private Relay Email 可正常收信（前提為維運已在 Apple Developer Console 註冊寄信網域），但使用者可在 Apple 端隨時停用轉寄。
6. **既有程式碼盤點**：
   - 後端：`apps/identity-api/Social/SocialProviders.cs`、`apps/identity-api/Controllers/ExternalAuthController.cs`、`apps/identity-api/Handlers/SocialLoginHandler.cs`、`docs/specs/identity-api-v1.yaml`。
   - 前端：`apps/member-web/src/types/auth.ts`、`SocialLoginButtons.vue`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`composables/useLoginHistory.ts`。
   - 測試：`tests/IdentityApi.Tests/Support/FakeOidcProvider.cs`（目前僅模擬 GET query callback 與靜態 `client_secret`）、`tests/IdentityApi.Tests/Features/Social/`、`e2e/`。

## 4. 假設與待決項目（供 `/grill-with-docs` 對齊）

1. **OpenIddict 整合方式與測試切換**：
   - 假設正式環境使用 OpenIddict 內建 `UseWebProviders().AddApple(...)`（處理 `https://appleid.apple.com`、ES256 `client_secret` JWT 動態簽發、`form_post`、`user` 欄位解析）；當設定覆寫 `Issuer`（測試指向 `FakeOidcProvider`）時，如何同時驗證 `client_secret` JWT 簽發、`form_post` 與 `user` 解析，須於對齊時定案（比照 Microsoft 走通用註冊＋事件，或擴充 `AddApple`／自訂註冊）。
2. **`client_secret` 金鑰設定方式**：
   - 假設需要 `Social__Apple__Enabled`、`Social__Apple__ClientId`（Services ID）、`Social__Apple__TeamId`、`Social__Apple__KeyId`，以及 `.p8` 私鑰（支援檔案路徑 `Social__Apple__PrivateKeyFile`，比照 `Ldap__ServicePasswordFile` 檔案掛載模式，或同時支援直接 PEM 字串 `Social__Apple__PrivateKey`）。
3. **`form_post` 跨站回呼與 `SameSite=Lax` Cookie 解法**：
   - 假設**不將** `.AspNetCore.Cookies` 或 `TrustedDeviceCookie` 降級為 `SameSite=None`（避免削弱全站 CSRF 防護）；改於 `POST /api/v1/auth/external/{provider}/callback` 驗完 OpenIddict 回應後，寫入一次性短效加密回呼票證（或暫存狀態）並回 `303 See Other` 導向同站 `GET` 端點接續處理，使瀏覽器在同站 `GET` 正常攜帶 `SameSite=Lax` 的 Session Cookie 與 TrustedDevice Cookie。
4. **姓名擷取與顯示名稱規則**：
   - 假設在 `ExternalAuthController` 解析顯示名稱時，優先取 `Claims.Name`，若無則組合 `Claims.GivenName` 與 `Claims.FamilyName`（依非空值以空白連接）；仍無時沿用既有 `SocialLoginHandler.DisplayNameFor` 退回 Email `@` 之前並截斷 50 字元。首次授權之外的回訪登入不會拿到姓名，亦不覆寫既有會員的 `DisplayName`。
5. **Private Relay Email 與 `email_verified` 信任策略**：
   - 需決策三種策略之一：
     - (A) 僅在 `email_verified == true` **且** `is_private_email != true`（非隱藏信箱）時信任並允許自動綁定既有已驗證會員；Private Relay Email 仍標記 Email 已驗證（可建立新會員並收信），但不觸發自動綁定（或永遠不自動綁定）。
     - (B) 只要 `email_verified == true` 一律信任（包含 Private Relay，因 Private Relay 不太可能碰撞既有會員，碰撞也應不綁定或由規則擋下）。
     - (C) 保守比照 Microsoft／LINE，Apple 一律視為未驗證、永不自動綁定。
6. **Apple 按鈕品牌規範與文案**：
   - 假設遵守 Apple Human Interface Guidelines：採用標準黑底白字（`#000000` / `#FFFFFF`，Hover 微調）與官方 Apple 標誌 SVG，文案與既有按鈕對齊為「使用 Apple 登入」（或依 Apple HIG 繁體中文規範評估「透過 Apple 登入」）。
7. **提供者端帳號刪除／撤銷通知（Apple Server-to-Server Notification）**：
   - 需決策本階段是否納入 Server-to-Server Notification Endpoint（處理 `consent-revoked`、`account-delete`、`email-disabled`、`email-enabled`）：
     - (A) 本階段不實作，明確記錄於 Out of Scope 與 ADR 0014（理由：本站目前僅 Web 登入、無原生 iOS App 帳號刪除審查強制要求，且可作為獨立後續工單）。
     - (B) 本階段納入最小端點（驗證 Apple RS256 JWT，收到 `consent-revoked`／`account-delete` 時軟刪除對應 `ExternalIdentity`）。
8. **測試接縫與 `FakeOidcProvider` 擴充**：
   - 假設擴充 `FakeOidcProvider` 支援 `response_mode=form_post`（產生 POST 表單欄位含 `code`、`state` 與選用 `user` JSON）、驗證 Token 端點收到的 `client_secret` 為合法 ES256 JWT（檢查 `iss=TeamId`、`sub=ClientId`、`aud=Issuer`、`kid=KeyId` 與簽章），並控制 `email_verified` 與 `is_private_email` claims。
9. **文件與 ADR 範圍**：
   - 假設補充 `docs/adr/0014-social-login-identity-and-linking.md` 記錄 Apple 特有架構決策（ES256 `client_secret`、`form_post` 同站跳轉保 `SameSite=Lax`、Email 信任策略與 S2S 通知評估）；確認 `GLOSSARY.md` 是否需新增詞彙（例如 Private Relay Email 或無新增）。
