# 提案審查：#219 Facebook 社群登入整合

**結論：通過**

---

## 逐項檢核表

### 一、目標與範圍（對照 `idea.md` §1–§2）

| 項目 | 狀態 | 說明 |
|---|---|---|
| 補齊提供者 `facebook`、訪客登入與無密碼會員建立 | 通過 | `proposal.md` §1、§2.3、§3.2 明確定義，無可用 Email 自動銜接補填流程。 |
| 既有會員綁定／解除綁定與既有安全規則（2FA、信任裝置、LoginAttempt、停權、員工禁用） | 通過 | `proposal.md` §1、§2.6、§3.2（情境 3、8）完整覆蓋且維持既有規則不變。 |
| Facebook 特有技術與安全特性（純 OAuth 2.0、`/me`、`appsecret_proof`、Email 未驗證、`RequestEmail`、品牌按鈕、回呼評估） | 通過 | `proposal.md` §1、§2.1–§2.5 逐一明確定案，無含糊保留項。 |
| 環境變數 `Social__Facebook__*` 獨立開關與憑證注入 | 通過 | `proposal.md` §2.4、§2.6 明確定義設定鍵、預設值、驗證規則與日誌不洩漏密鑰要求。 |
| 規格書、OpenAPI、進度文件、前端 `member-web` 與 BDD／E2E 測試規劃 | 通過 | `proposal.md` §2.5、§2.6、§3 列出具體檔案對應點與驗證指令。 |
| 範圍紀律（遵守 Out of Scope、不擅自膨脹） | 通過 | 完整保留 `idea.md` §2 所有不做項目；不引入額外套件、不新增多餘 API 端點、不另立新 ADR。 |

### 二、待決項目定案檢核（對照 `idea.md` §4 第 1–9 點）

| 編號 | 待決項目 | 狀態 | `proposal.md` 定案摘要 |
|---|---|---|---|
| 1 | OpenIddict 整合方式（`AddFacebook` vs 通用 OAuth 2.0 單一路徑） | 通過 | §2.1 定案：不用寫死 `v16.0` 的 `AddFacebook`，正式與測試統一採 `OpenIddictClientRegistration` ＋ 靜態 `OpenIddictConfiguration` 單一路徑。 |
| 2 | 無 `id_token`、Graph API `/me` 欄位、版本與 `appsecret_proof` | 通過 | §2.1、§2.2、§2.4 定案：無 `id_token`；`GraphApiVersion` 預設 `v22.0`（格式 `^v\d+\.\d+$`）；`/me` 走 `Authorization: Bearer` 並依 `RequestEmail` 請求 `id,name,email` 或 `id,name`；一律附帶小寫十六進位 HMAC-SHA256 `appsecret_proof`。 |
| 3 | Email 信任策略 | 通過 | §2.3 定案：`TrustsEmailVerified = false`，Email 一律未驗證、永不自動綁定（碰撞導回 `social=link-required&provider=facebook`），新會員 `EmailVerifiedAt = null`，無可用 Email 走補填。 |
| 4 | `RequestEmail` 與 Scope 設定 | 通過 | §2.4 定案：預設 `true`（`public_profile`、`email`，明確不帶 `openid`/`profile`）；`false` 僅請求 `public_profile` 與 `fields=id,name`。 |
| 5 | 設定契約與 Fail-Closed 行為 | 通過 | §2.4 定案：定義 `Social:Facebook` 6 個欄位；未啟用、缺 `ClientId`/`ClientSecret`、`GraphApiVersion` 或 `Issuer` 格式無效皆視同未啟用（不進清單、端點回 404），記警告且不印密鑰。 |
| 6 | 資料刪除回呼與取消授權回呼評估 | 通過 | §1、§4 定案採選項 (A)：本階段不實作 Meta 回呼端點，Live Mode 採靜態「資料刪除指示網址」，未來需求另立工單。 |
| 7 | Facebook 品牌按鈕規範與文案 | 通過 | §2.5 定案：`#1877F2` 底色、純白 `#FFFFFF` 文字與官方「f」SVG（Hover `#166FE5`）；文案採全站一致的「使用 Facebook 登入」。 |
| 8 | 測試接縫（擴充 `FakeOidcProvider` vs 獨立假提供者） | 通過 | §3.1 定案：新增獨立 `FakeFacebookProvider : HttpMessageHandler`（`tests/IdentityApi.Tests/Support/FakeFacebookProvider.cs`），保持 `FakeOidcProvider` 專注 OIDC。 |
| 9 | 文件與 ADR 範圍 | 通過 | 頁首與 §4 定案：補充 `docs/adr/0014-social-login-identity-and-linking.md`（不另立新 ADR）；`GLOSSARY.md` 不新增詞彙，僅於 `External Identity` 範例補上 Facebook。 |

---

## 優點／已妥善處理的重點

1. **技術與安全細節自洽且準確**：
   - 明確釐清 Facebook 機密用戶端採 `client_secret_post`、不宣告 `JwksUri` 與 `CodeChallengeMethodsSupported`（避免與 Facebook 公用用戶端 PKCE 衝突），並清楚交代 CSRF 由 OpenIddict Client 的簽章加密 `state` 與 correlation cookie 負責。
   - `/me` 存取權杖走 `Authorization: Bearer` Header 而非 URL 查詢字串，避免敏感權杖落入伺服器存取日誌；`appsecret_proof` 無論後台設定一律附帶，具備防禦縱深。
   - 雙網域（`www.facebook.com`／`graph.facebook.com`）與單一測試 `Issuer` 覆寫的端點組裝規則清楚，且保留 `{GraphApiVersion}` 路徑段，讓正式與測試走同一條程式碼路徑。
2. **邊界條件與錯誤處理嚴謹**：
   - 明確定義「可用 Email」門檻（格式合法、≤ 254 字元、排除 `@void.invalid`）、缺 `id` 失敗、缺 `name` fallback、`OAuthException` 與取消授權統一走 `EnableErrorPassthrough()` 回導 `social=error&code=failed` 且不回 500。
   - 事件攔截（`fields`、`appsecret_proof`、`id` → `sub` 映射）皆明確限定僅針對 `facebook`，不污染既有四家 OIDC 提供者。
3. **可實作性與可驗證性高**：
   - 設定鍵、OpenAPI 變更點、前端 5 個檔案路徑、`FakeFacebookProvider` 模擬的 3 條端點與 8 組 BDD 必測情境皆具體明確，可直接無縫進入 `/to-spec`。

---

## 缺陷清單

**無阻擋缺陷。**

以下為非阻擋小提醒，建議在 `/to-spec` 撰寫規格時順手補明確，減少實作解讀空間：

1. **`/me` 參數傳遞位置與 HMAC 編碼**：§2.2 提到於 UserInfo 請求事件附加 `fields` 與 `appsecret_proof`，建議在規格書中明文寫清兩者皆作為 `/me` GET 請求的查詢參數（query parameters），且 HMAC-SHA256 輸入皆以 UTF-8 位元組編碼（與 §3.1 `FakeFacebookProvider` 驗證方式完全對齊）。
2. **設定驗證細節（空白與 URI Scheme）**：§2.4 的 Fail-Closed 條件在規格書中可明確界定：
   - `ClientId`、`ClientSecret` 以 `IsNullOrWhiteSpace` 判斷缺漏；
   - `GraphApiVersion` 若環境變數明確設為空字串時，是視為格式無效（Fail-Closed）還是退回預設 `v22.0`；
   - `Issuer` 除檢查為合法絕對 URI 外，限定 scheme 為 `https`（或 `http`/`https`），避免非 HTTP(S) URI 通過檢查。
3. **BDD 測試覆蓋微補**：
   - §3.2 情境 1（Fail-Closed）可順帶覆蓋 `Issuer` 格式無效的案例，與 §2.4 條件一一對應。
   - §3.2 情境 7（錯誤與異常處理）可順帶補列 Token 端點（`/oauth/access_token`）回傳非 200 錯誤的案例，與 §2.2 所述錯誤情境完全對齊。
   - 若已登入會員於「手動綁定」流程中發生 Facebook 取消授權或 `/me` 錯誤，建議在 `/to-spec` 明文確認其回導頁面與查詢參數格式與既有四家一致。
