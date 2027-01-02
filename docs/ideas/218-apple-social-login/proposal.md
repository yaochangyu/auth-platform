# 提案書：#218 Apple 社群登入整合

> 對應想法單：GitHub Issue #218（[idea.md](./idea.md)）
> 對齊方式：`/grill-with-docs`（兩輪設計樹盤問 Q1–Q11 完成收斂，無未決分歧）
> 領域文件同步：`docs/adr/0014-social-login-identity-and-linking.md`（已補充 Apple 決策）、`GLOSSARY.md`（不新增詞彙，僅於 `External Identity` 範例補上 Apple）

## 1. 目標與範圍

在既有社群登入（Social Login）架構下新增提供者 **Apple（Sign in with Apple）**（提供者代碼 `apple`），支援訪客以 Apple 登入與自動建立無密碼會員（Passwordless Member）、無可用 Email 時走補填流程，以及既有會員於會員中心綁定／解除綁定 Apple 外部身分（External Identity）。

**不在範圍內（Out of Scope）**：
- 不變更 ADR 0014 已定之核心社群登入規則（`(Provider, sub)` 識別、不儲存提供者 Token、解除採軟刪除、無密碼會員敏感操作回 `password-not-set`、2FA 與信任裝置規則、員工禁止社群登入）。
- 不實作 Apple Server-to-Server Notification Endpoint（`consent-revoked`、`account-delete`、`email-disabled`、`email-enabled`）：本階段僅為 Web 瀏覽器登入整合、非原生 iOS App，無 App Store Review 強制要求；未來若上架原生 iOS App 或需要即時同步 Apple 端撤銷／刪帳事件時，另開獨立工單實作。
- 不實作原生 iOS App 的 `ASAuthorizationAppleIDProvider` Token 直接交換端點、Facebook 社群登入，或開發者後台（Developer Portal）／管理後台（Admin Console）專屬社群登入。
- 自動化測試不連向真實 Apple 伺服器；Apple Developer Program 申請 Services ID、`.p8` 私鑰與 SPF/DKIM 寄信網域註冊（Sign in with Apple for Email Communication）屬維運部署作業。

## 2. 已定設計決策

### 2.1 OpenIddict 單一實作路徑與 ES256 `client_secret` JWT 動態簽發
- **單一實作路徑**：正式環境與 BDD 測試（覆寫 `Issuer` 指向行程內 `FakeOidcProvider`）必須走**同一條**註冊、ES256 `client_secret` JWT 動態簽發與 `form_post` 解析路徑，禁止「正式走 `AddApple()`、測試走另一套通用 OIDC」的雙軌分岐，亦不引入額外第三方 OAuth 套件。
  - 實作階段優先評估 OpenIddict 7.5.0 內建 `UseWebProviders().AddApple(...)` 是否支援於測試覆寫 `Issuer`；若不支援，則統一採用通用 OIDC `OpenIddictClientRegistration`（預設 Issuer `https://appleid.apple.com`、回呼路徑 `/api/v1/auth/external/apple/callback`、`response_mode=form_post`、`scope=openid email name`）搭配 OpenIddict Client 事件處理器，確保正式與測試路徑完全一致。
- **即時短效 ES256 `client_secret` JWT**：每次向 Token 端點換票時，以 `TimeProvider` 即時簽發效期 **5 分鐘** 的 ES256 JWT（不做長效快取，縮小憑證外洩窗口、省去多實例快取與金鑰輪換同步複雜度，並利於測試時鐘控制）：
  - Header：`alg = "ES256"`、`kid = KeyId`
  - Payload：`iss = TeamId`、`sub = ClientId`、`aud = <Issuer 去尾斜線>`（正式為 `https://appleid.apple.com`）、`iat`、`exp = iat + 5 分鐘`（遠低於 Apple 6 個月上限）

### 2.2 設定契約與 Fail-Closed 行為
設定節為 `Social:Apple`（環境變數前綴 `Social__Apple__`）：
- `Enabled`（bool）：獨立開關。
- `ClientId`（string）：Apple Services ID。
- `TeamId`（string）：Apple Developer Team ID（10 碼）。
- `KeyId`（string）：Sign in with Apple Key ID（10 碼）。
- `PrivateKeyFile`（string，建議正式環境使用）：`.p8` ECDSA P-256 PEM 檔案路徑（對齊 `Ldap__ServicePasswordFile` 檔案掛載慣例）；與 `PrivateKey` 同時存在時以 `PrivateKeyFile` 優先。
- `PrivateKey`（string，選用）：直接提供 PEM 字串，便於容器／測試環境注入；與 `PrivateKeyFile` 擇一提供。
- `Issuer`（string，選用）：預設 `https://appleid.apple.com`，測試環境覆寫指向 `FakeOidcProvider`。
- **Fail-Closed**：`Enabled` 為 `false`，或缺少 `ClientId`／`TeamId`／`KeyId`／私鑰，或 `.p8` 檔案不可讀／私鑰格式無效時，比照既有提供者視同未啟用（不進提供者清單、登入／綁定端點回 404），啟動時記錄警告且**絕不**在日誌印出私鑰內容，不讓服務崩潰。

### 2.3 `form_post` 跨站回呼、`303 See Other` 與 `SameSite=Lax` Cookie 相容性
Apple 規定只要 `scope` 包含 `email` 或 `name`，就強制使用 `response_mode=form_post`（跨站 `POST` 表單回呼）。本站 `.AspNetCore.Cookies`（Session Cookie）與 `TrustedDeviceCookie` 皆為 `SameSite=Lax`，瀏覽器在跨站 `POST` 時不會攜帶，直接處理將導致「已登入會員綁定 Apple 失敗」與「信任裝置 2FA 失效」。

決策為**維持全站 Cookie `SameSite=Lax` 不變**（不降級全站 CSRF 防護），改採同站 `303 See Other` 跳轉完成流程：
1. `ExternalAuthController` 回呼端點 `/api/v1/auth/external/{provider}/callback` 同時接受 `GET`（既有 Google／Microsoft／LINE，維持 `302 Found`）與 `POST`（Apple `form_post`）。
2. **`POST` 驗證失敗／使用者取消**：不建立完成票證，直接以 **`303 See Other`** 導回發起綁定頁（`returnUrl?social=error&code=failed`）或會員登入頁（`social=error&code=failed`），確保瀏覽器改以 `GET` 載入目標頁而不重送 `POST`。
3. **`POST` 驗證成功**：
   - 新增極短效資料表 **`social_callback_tickets`**（比照 `SocialSignupTicket` 模式），保存 `Id`、`Provider`、`Subject`、`Email`、`EmailVerified`、`IsPrivateEmail`、`Name`、`ReturnUrl`、`LinkMemberId`、`ExpiresAt`（2 分鐘）與 `ConsumedAt`。
   - 寫入一筆票證後，將經 Data Protection 保護的票證 ID（或 256-bit 高熵不透明碼）帶入查詢參數 `?ticket=...`（**不將 `email`、`sub` 等 PII 放進 URL**），回傳 **`303 See Other`** 導向同站 **`GET /api/v1/auth/external/{provider}/callback/complete?ticket=...`**。
4. **同站 `GET .../callback/complete` 原子核銷**：
   - 以資料庫原子更新核銷（`WHERE Id = @id AND Provider = @provider AND ConsumedAt IS NULL AND ExpiresAt > @now`），保證多實例部署下嚴格單次消費、防止重放。
   - 核銷失敗／過期／重放一律導回登入頁 `social=error&code=failed`。
   - 核銷成功後，瀏覽器此同站 `GET` 請求已正常攜帶 `SameSite=Lax` 的 `.AspNetCore.Cookies` 與 `TrustedDeviceCookie`，接著完全走既有綁定（驗證目前登入會員與 `LinkMemberId` 一致）與登入（含 2FA 信任裝置、補填 Email、停權擋下、登入紀錄）流程。
   - 過期／已核銷紀錄納入既有的背景過期清理機制。

### 2.4 Private Relay Email（`is_private_email`）與 `email_verified` 信任策略
- Apple `id_token` 中的 `email_verified` 與 `is_private_email` 可能為字串 `"true"`/`"false"` 或布林 `true`/`false`，解析邏輯須同時相容兩種型別；缺失或無法解析一律視為 `false`。
- **信任與自動綁定邊界**：
  - **Email 驗證狀態**：Apple 回報 `email_verified == true` 時（包含 `@privaterelay.appleid.com` 隱藏信箱），新建無密碼會員之 Email 標記為**已驗證**（Private Relay 可正常收信，讓新會員可直接收驗證碼設定密碼，無須重複驗證）；若 `email_verified != true`，標記為未驗證。
  - **自動綁定規則**：僅在 **`email_verified == true` 且 `is_private_email != true`**（已驗證且非 Private Relay 隱藏信箱），且本站既有會員 Email 已驗證（非 LDAP 員工、無多筆衝突、未綁定同提供者其他 `sub`）時，才自動綁定；若 `is_private_email == true` 且恰好碰撞本站既有 Email，**永不自動綁定**，一律導回 `social=link-required&provider=apple`。
  - **無可用 Email**：沒有 `email`、格式不合法、超過 254 字元或屬保留網域（`@void.invalid`）時，沿用既有補填 Email 流程。

### 2.5 僅首次授權回傳姓名的處理方式
- Apple 授權請求 `scope` 設為 **`openid`、`email`、`name`**（對齊 Apple Discovery 的 `scopes_supported`，不帶 `profile`）。
- Apple `id_token` 不含姓名，僅在首次授權的 `form_post` 表單 `user` 欄位回傳 JSON（`{"name":{"firstName":"...","lastName":"..."}}`）。
- 顯示名稱解析順序：`Claims.Name` → 組合 `Claims.GivenName` 與 `Claims.FamilyName`（非空值以空白連接，並沿用既有 `SocialLoginHandler.DisplayNameFor` 截斷至 50 個 Unicode 字元）→ 皆無時退回 Email `@` 之前（同樣截斷 50 字元）。
- 回訪登入（Apple 不再傳 `user` 欄位）**不覆寫**既有會員的 `DisplayName`。
- 首次登入若因無可用 Email 進入補填流程，既有 `SocialSignupTicket.Name` 欄位直接保留該次帶來的顯示名稱，無須修改補填票證資料表。

### 2.6 Apple 品牌按鈕規範與前端整合（`member-web`）
- **`SocialLoginButtons.vue`**：
  - 遵守 Apple Human Interface Guidelines：採用標準**黑底白字**（底色 `#000000`、白色文字與官方 Apple 標誌 SVG `#FFFFFF`，Hover 微調為 `#1F1F1F` 或適度透明度），維持清晰對比度（含 loading／disabled 狀態）。
  - 按鈕文案採 **「使用 Apple 登入」**（與「使用 Google 登入」「使用 Microsoft 登入」「使用 LINE 登入」維持全站一致）。
- **其餘 `member-web` 同步更新**：
  - `apps/member-web/src/types/auth.ts`：`SocialProviderName` 新增 `'apple'`。
  - `apps/member-web/src/components/SocialIdentityList.vue`：`NAMES` 新增 `apple: 'Apple'`。
  - `apps/member-web/src/components/SocialLoginNotice.vue`：`PROVIDER_NAMES` 新增 `apple: 'Apple'`。
  - `apps/member-web/src/composables/useLoginHistory.ts`：`LOGIN_METHODS` 新增 `apple: 'Apple'`。

### 2.7 API 契約與文件更新（API First）
- `docs/specs/identity-api-v1.yaml`：
  - `SocialProvider` enum 與 `LoginAttempt.method` enum 加入 `apple`。
  - `/api/v1/auth/external/{provider}/callback` 補充 `POST`（`application/x-www-form-urlencoded`，回 `303`）規格，並新增 `/api/v1/auth/external/{provider}/callback/complete`（`GET`，查詢參數 `ticket`，回 `302`）端點定義。
- 規格書與進度文件：建立 Apple 社群登入專章規格（比照 `docs/specs/line-social-login-spec.md`），並於 `docs/specs/social-login-spec.md` 與 `docs/social-login-progress.md` 更新狀態與維運設定說明（含 `.p8` 私鑰掛載與 Apple Email Communication 網域設定提醒）。
- 產出物（`docs/specs/auth-platform-all-v1.yaml`、`docs/auth-platform-spec-guide.html`、圖表等）一律透過 `npm run docs:build` 重新產生，不手改。

## 3. 測試策略（行程內假提供者與 BDD）

### 3.1 擴充 `FakeOidcProvider`（`tests/IdentityApi.Tests/Support/FakeOidcProvider.cs`）
在不影響既有 Google／Microsoft／LINE 測試的前提下，擴充支援 Apple 特性：
- **支援 `response_mode=form_post`**：模擬提供者產生 `application/x-www-form-urlencoded` 表單欄位（`code`、`state`、選用首次授權 `user` JSON，或取消時之 `error=user_cancelled_authorize`、`state`），讓測試以真實 `POST` 呼叫 `/api/v1/auth/external/apple/callback`。
- **驗證 ES256 `client_secret` JWT**：於 `/token` 端點可啟用驗證收到的 `client_secret` 為合法 ES256 JWT，以對應公鑰驗簽並檢核 `kid == KeyId`、`iss == TeamId`、`sub == ClientId`、`aud == Issuer（去尾斜線）`、與 `exp - iat` 效期（5 分鐘）。
- **控制 `email_verified` 與 `is_private_email` 型別與值**：可設定字串 `"true"`/`"false"` 或布林值，以及可省略 `email` 模擬補填情境。

### 3.2 必測 BDD 情境（`tests/IdentityApi.Tests/Features/Social/`）
1. **設定註冊與 Fail-Closed**：有效 `ClientId`、`TeamId`、`KeyId`、`PrivateKeyFile`（與 `PrivateKey` 兩種來源）啟用 `apple` 時主機正常啟動、提供者清單含 `apple`、授權請求帶 `scope=openid email name` 與 `response_mode=form_post`；缺任一欄位或私鑰無效時視同未啟用（端點回 404）。
2. **首次 `form_post` 登入（ES256 `client_secret`＋首次授權姓名）**：驗證 `/token` 收到合法 ES256 `client_secret` JWT；`POST /callback` 回 `303` 導向同站 `GET /callback/complete?ticket=...`；成功建立無密碼會員、姓名取自首次授權 `user` JSON、Email 標記已驗證、登入紀錄 `method` 為 `apple`。
3. **回呼票證單次核銷與防重放**：重放同一張 `ticket` 或使用過期票證呼叫 `GET /callback/complete`，導回登入頁 `social=error&code=failed`，不建立 Session。
4. **使用者取消 `form_post` 回呼**：提供者回傳 `error=user_cancelled_authorize`，`POST /callback` 直接回 `303` 導回登入頁（或發起綁定頁）`social=error&code=failed`。
5. **Email 信任與 Private Relay 邊界**：
   - 真實已驗證 Email（`email_verified="true"`、`is_private_email="false"`）碰撞本站已驗證會員 → 自動綁定並登入。
   - Private Relay Email（`email_verified="true"`、`is_private_email="true"`）無對應會員 → 建立無密碼會員且 Email 標記已驗證；若碰撞本站既有會員 → 永不自動綁定，導回 `social=link-required&provider=apple`。
   - 無可用 Email → 導向補填 Email 流程，並保留首次授權帶入之姓名。
6. **回訪登入不覆寫姓名**：二次登入不再傳 `user` 欄位，直接以 `(apple, sub)` 登入，既有 `DisplayName` 維持不變。
7. **跨站 `form_post` 下綁定流程與 2FA 信任裝置**：
   - 已登入會員發起綁定 Apple，經 `POST /callback`（不帶 Session Cookie）`303` 轉同站 `GET /callback/complete`（帶 `SameSite=Lax` Session Cookie）成功綁定；解除綁定（需密碼＋軟刪除）與員工／停權擋下回歸驗證。
   - 已啟用 2FA 且持有 `SameSite=Lax` 信任裝置 Cookie 的會員以 Apple 登入，經 `303` 轉同站 `GET` 後可正確讀取信任裝置 Cookie 略過第二步；無信任裝置時正常要求第二步。

### 3.3 前端與完整回歸驗證
- `apps/member-web`：`vue-tsc -b` 與 `vite build` 通過。
- 併回前依專案規範執行完整測試：`dotnet test AuthPlatform.slnx -m:1`、隔離的 `npm run test:e2e`（涵蓋 Apple 按鈕呈現與登入頁整合）、`npm run docs:build` 與 `npm run check`。

## 4. 領域模型與 ADR 決策摘要

- **`GLOSSARY.md`**：不新增詞彙（本次未引入新領域概念），僅於 `External Identity` 說明範例補上 Apple。
- **`docs/adr/0014-social-login-identity-and-linking.md`**：補充 Apple 的架構決策（單一註冊路徑＋每次換票即時簽發 5 分鐘 ES256 `client_secret` JWT、`form_post` 採 `303 See Other`＋短效單次 `social_callback_tickets` 轉同站 `GET` 以維持全站 `SameSite=Lax`、Private Relay Email 永不自動綁定之信任邊界，以及本階段不實作 Apple Server-to-Server Notification Endpoint 之評估結論），不另立新 ADR。
