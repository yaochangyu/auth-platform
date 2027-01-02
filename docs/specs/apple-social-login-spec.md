# 功能規格書：會員中心 Apple 社群登入整合

> 對應想法單：GitHub Issue #218
> 基礎規格：[會員中心第三方社群登入](./social-login-spec.md)
> 相關架構決策：[ADR 0014：社群登入：外部身分、綁定規則與無密碼會員](../adr/0014-social-login-identity-and-linking.md)

## Problem Statement

會員中心已規劃並支援 Google、Microsoft 與 LINE 社群登入（Social Login），但大量 iOS／macOS 使用者習慣使用的 **Sign in with Apple** 尚未納入。缺少 Apple 登入選項不僅提高 Apple 生態使用者的註冊與回訪摩擦，也使重視隱私（如 Hide My Email）的訪客無法一鍵使用會員中心。

直接把 Apple 接入既有社群登入架構，有五項 Apple 特有的技術、安全與體驗風險必須在規格中明確處理：

- **動態 ES256 `client_secret` JWT**：Apple 不使用靜態 Client Secret，而是要求在向 Token 端點換票時，以開發者帳號的 Team ID、Key ID 與 `.p8` ECDSA P-256 私鑰動態簽發 ES256 JWT 作為 `client_secret`。若金鑰載入欠缺嚴格驗證或靜默回退，將造成執行期錯誤或憑證管理風險。
- **跨站 `form_post` 回呼與 `SameSite=Lax` Cookie 衝突**：Apple 規定只要授權請求包含 `email` 或 `name` scope，就強制以跨站 `POST`（`response_mode=form_post`）回呼。本站的 Session Cookie 與信任裝置（Trusted Device）Cookie 皆為 `SameSite=Lax`，瀏覽器在跨站 `POST` 時不會攜帶，直接處理會導致已登入會員「綁定 Apple 永遠失敗」與「已信任裝置的二階段驗證（Second Factor）失效」；若為了遷就 Apple 而將全站 Cookie 降級為 `SameSite=None`，又會削弱全站 CSRF 防護。
- **僅首次授權透過未簽章表單回傳姓名**：Apple 的 `id_token` 永遠不含姓名，僅於首次授權時在 `form_post` 表單的 `user` JSON 欄位附帶姓名（與未簽章的 Email）；若未安全解析與保留首次姓名，顯示名稱會退回 Email 前綴（使用 Hide My Email 時更會變成亂碼），若誤信未簽章 `user.email` 則會形成身分偽造漏洞。
- **Hide My Email（Private Relay Email）與 `email_verified` 型別差異**：Apple 的 `email_verified` 與 `is_private_email` 在 `id_token` 中可能以字串 `"true"`/`"false"` 或布林值出現；Private Relay Email（`@privaterelay.appleid.com`）雖可正常收信，但絕不應與本站既有會員自動綁定。
- **提供者端帳號刪除／撤銷通知（Server-to-Server Notification）範圍**：須明確界定本階段 Web 登入是否納入 Apple S2S 通知端點，避免規格模糊或過度設計。

## Solution

依既有社群登入架構與 ADR 0014 規則，在會員中心新增社群登入提供者 **Apple**（提供者代碼 `apple`）：

- **單一通用 OIDC 註冊路徑與即時 ES256 `client_secret` JWT**：統一以通用 OIDC 註冊 Apple（預設 Issuer `https://appleid.apple.com`、`response_mode=form_post`、`scope=openid email name`），確保正式環境與 BDD 測試覆寫 Issuer 時走完全同一條路徑；每次向 Token 端點換票時即時簽發 5 分鐘短效 ES256 `client_secret` JWT，並於啟動時嚴格驗證 `.p8` ECDSA P-256（PKCS#8 PEM）私鑰，缺失或無效時採 Fail-Closed（視同未啟用、絕不印出私鑰）。
- **`form_post` 同站 `303 See Other` 跳轉保 `SameSite=Lax`**：維持全站 Session Cookie 與信任裝置 Cookie 的 `SameSite=Lax` 不變；`POST` 回呼驗完 OpenIddict 後寫入極短效（2 分鐘）資料庫票證並回傳 `303 See Other` 導向同站 `GET` 完成端點（URL 僅帶 256-bit 高熵不透明碼、不暴露 PII），由同站 `GET` 原子單次核銷後正常讀取 `SameSite=Lax` Cookie，完整支援已登入會員綁定與 2FA 信任裝置。
- **嚴格 Email 信任與 Private Relay 防護邊界**：Email 一律僅取自經 RS256 驗簽之 `id_token`（嚴禁信任表單 `user.email`）；`email_verified == true` 時新建無密碼會員（Passwordless Member）的 Email 標記為已驗證（含 Private Relay）；**自動綁定既有已驗證會員僅限 `email_verified == true` 且非 Private Relay**（`is_private_email` 為 `true`、無法解析、或網域屬 `@privaterelay.appleid.com` 時一律永不自動綁定）。
- **首次授權姓名擷取與保留**：於 `POST` 回呼容錯解析首次授權 `user` JSON 的姓名，與既有顯示名稱規則（50 字元截斷）整合，回訪登入不覆寫既有會員姓名，走補填 Email 流程時沿用既有補填票證保留該姓名。
- **品牌合規與明確範圍**：登入頁新增符合 Apple Human Interface Guidelines 的黑底白字「使用 Apple 登入」按鈕，同步更新會員中心外部身分（External Identity）管理、提示訊息與登入紀錄（LoginAttempt）；本階段不實作 Apple Server-to-Server Notification Endpoint（已記錄於 ADR 0014 與 Out of Scope）。

## User Stories

### 登入與註冊
1. As a 訪客, I want 在會員登入頁看到符合 Apple 品牌規範的黑底白字「使用 Apple 登入」按鈕, so that 我能快速辨識並以 Apple 帳號登入。
2. As a 首次使用 Apple 登入且授權真實已驗證 Email 與姓名的訪客, I want 系統自動為我建立無密碼會員、標記 Email 為已驗證並帶入我在首次授權提供的姓名, so that 我不必重填註冊表單。
3. As a 首次使用 Apple 登入並選擇 Hide My Email（Private Relay Email）的訪客, I want 系統以轉寄信箱建立無密碼會員並標記 Email 為已驗證, so that 我能保護個人信箱且可直接收取驗證碼設定密碼。
4. As a 首次使用 Apple 登入但未提供姓名（或表單姓名欄位缺失／格式異常）的訪客, I want 系統容錯略過異常並以 Email `@` 之前作為預設顯示名稱, so that 登入流程不會因此中斷。
5. As a 首次使用 Apple 登入但 `id_token` 未包含可用 Email（缺失、格式不合法、超過 254 字元或屬保留網域）的訪客, I want 被導向補填 Email 頁並完成驗證碼驗證後建立會員，且保留我首次授權時提供的姓名, so that 我仍能順利完成註冊。
6. As a 首次使用 Apple 登入且 `id_token` 回報 `email_verified` 為 `false`（或缺失）的訪客, I want 系統建立無密碼會員但將 Email 標記為未驗證, so that 系統維持一致的 Email 驗證安全標準。
7. As a 回訪的 Apple 會員, I want 以同一個 Apple 外部身分一鍵登入且系統不覆寫我既有的顯示名稱, so that 我的個人資料不會因 Apple 回訪不再回傳姓名而被清空或覆蓋。
8. As a 會員, I want 透過 Apple 登入後回到我原本要前往的頁面（包含第三方應用程式的授權流程）, so that 授權與瀏覽流程不會被打斷。
9. As a 在 Apple 授權頁取消同意的訪客, I want 瀏覽器以安全的 `GET` 方式導回登入頁並看到清楚的失敗提示, so that 我不會遇到表單重送警告並可重新操作。

### 綁定既有帳號與解除綁定
10. As a 既有已驗證會員, I want 使用相同真實已驗證 Email（非 Private Relay）的 Apple 帳號首次登入時自動綁定並登入, so that 我不會產生重複帳號。
11. As a 既有會員, I want 當 Apple 登入回傳 Private Relay Email（或 `is_private_email` 無法解析、或 `email_verified` 非 `true`）且與本站 Email 相同時永不自動綁定, so that 沒有人能藉由隱藏或未驗證信箱接管我的帳號。
12. As a 既有會員, I want 不能自動綁定時被引導回登入頁並看到「請先以原本的方式登入，再到會員中心綁定 Apple 帳號」提示, so that 綁定一定經過我本人確認。
13. As a 已登入會員, I want 在會員中心「已綁定的社群帳號」區塊發起綁定 Apple，即使 Apple 使用跨站 `form_post` 回呼也能成功綁定到我的帳號, so that 我日後能以 Apple 登入且不須降低全站 Cookie 安全性。
14. As a 已登入會員, I want 在綁定 Apple 過程於 Apple 授權頁取消或發生驗證失敗時，安全導回我發起綁定的白名單頁面並看到失敗提示, so that 頁面不會發生開放重新導向或表單重送問題。
15. As a 會員, I want 在會員中心看到已綁定的 Apple 外部身分、綁定時間與最後登入時間, so that 我能掌握所有登入管道。
16. As a 會員, I want 嘗試綁定已被其他會員使用、或重複綁定 Apple 時被明確拒絕並導回錯誤狀態, so that 外部身分不會混淆或遭搶佔。
17. As a 會員, I want 輸入目前密碼解除 Apple 綁定, so that 該 Apple 外部身分立即失效且不會再被自動綁回。
18. As a 無密碼會員, I want 在解除 Apple 綁定前被提示須先設定密碼, so that 我不會把自己鎖在帳號之外。

### 二階段驗證、安全與帳號限制
19. As a 已啟用二階段驗證的會員, I want 以 Apple 登入後仍須通過第二因子驗證, so that 我的帳號安全不會因社群登入而被繞過。
20. As a 已在信任裝置登入的會員, I want 即使 Apple 使用跨站 `form_post` 回呼，仍能正確辨識我的 `SameSite=Lax` 信任裝置並略過第二因子, so that 使用體驗與其他登入方式一致。
21. As a 停權（Suspended）或未啟用（Pending）的會員, I want 以 Apple 登入同樣被拒絕並記錄失敗登入紀錄, so that 處分與狀態控管不會被繞過。
22. As a 員工（Employee，LDAP 密碼來源）, I want 維持不能以 Apple 登入或綁定 Apple 的限制, so that 內部帳號治理規則保持一致。
23. As a 會員, I want 登入紀錄中以「Apple」清楚標示 Apple 社群登入嘗試, so that 我能檢視異常登入並辨識來源。
24. As a 平台營運, I want Apple 跨站 `POST` 回呼轉換成同站 `GET` 的完成票證為 256-bit 高熵不透明碼、2 分鐘內單次原子核銷且禁止快取與 Referer 外洩, so that 票證無法被重放、猜測或外洩會員個資。
25. As a 平台營運, I want 系統嚴格只信任經 RS256 驗簽之 `id_token` 中的 Email，絕不讀取未簽章表單 `user.email`, so that 攻擊者無法透過竄改表單欄位冒用他人信箱。

### 營運設定與擴充
26. As a 平台營運, I want 透過環境變數獨立開關 Apple 並注入 Client ID（Services ID）、Team ID、Key ID 與 `.p8` 私鑰（優先以檔案掛載，亦支援直接 PEM 字串）, so that 機密不進版控且便於容器化部署。
27. As a 平台營運, I want 當 `PrivateKeyFile` 讀檔失敗或私鑰非合法 ECDSA P-256（PKCS#8 PEM）格式時，系統於啟動階段即採 Fail-Closed（視同未啟用、不靜默回退、不讓主機崩潰且日誌絕不印出私鑰）, so that 設定錯誤不會在線上換票時才爆發 500 錯誤或洩漏機密。
28. As a 平台營運, I want 未啟用 Apple 時登入頁不顯示 Apple 按鈕、外部登入與綁定端點回 404, so that 未就緒的提供者不會暴露給使用者。

## Implementation Decisions

### 1. OpenIddict 單一實作路徑與即時 ES256 `client_secret` JWT
- **單一註冊路徑定案**：統一採用通用 OIDC `OpenIddictClientRegistration` 註冊 Apple（不使用無法覆寫 Issuer 的內建 `AddApple` 靜態環境整合），確保正式環境與 BDD 測試覆寫 Issuer 時 100% 走同一條程式碼路徑，不引入額外第三方套件。
  - 提供者代碼：`apple`
  - 預設 Issuer：`https://appleid.apple.com`（無尾斜線，對齊 Apple Discovery；可由設定覆寫供測試指向假提供者）
  - 回呼路徑：`/api/v1/auth/external/apple/callback`
  - 授權請求參數：`response_mode=form_post`、`scope=openid email name`（對齊 Apple Discovery，不帶 `profile`）
- **即時短效 ES256 `client_secret` JWT**：於 OpenIddict Client 的 Token 請求準備事件中，依提供者名稱（`apple`）判定，以 `TimeProvider` 即時簽發效期 **5 分鐘** 的 ES256 JWT 注入 `client_secret` 表單欄位（不做長效快取，縮小憑證外洩窗口並免除多實例快取與金鑰輪換問題）：
  - Header：`alg = "ES256"`、`kid = KeyId`
  - Payload：`iss = TeamId`、`sub = ClientId`、`aud = <設定之 Issuer 去除尾斜線>`（正式為 `https://appleid.apple.com`）、`iat`、`exp = iat + 5 分鐘`（遠低於 Apple 6 個月上限）

### 2. 設定契約與啟動期 Fail-Closed 驗證
- 設定節為 `Social:Apple`（環境變數前綴 `Social__Apple__`）：
  - `Enabled`（bool）
  - `ClientId`（Apple Services ID）
  - `TeamId`（10 碼 Team ID）
  - `KeyId`（10 碼 Key ID）
  - `PrivateKeyFile`（`.p8` PEM 檔案路徑，正式環境建議使用，對齊 `Ldap__ServicePasswordFile` 檔案掛載慣例）
  - `PrivateKey`（選用，直接 PEM 字串，相容環境變數中的字面 `\n` 換行字元，便於容器／測試注入）
  - `Issuer`（選用，預設 `https://appleid.apple.com`）
- **優先序與嚴格 Fail-Closed**：
  - 若 `PrivateKeyFile` 有非空白設定值，一律只讀取該檔案；**讀檔失敗或內容無效時直接 Fail-Closed，絕不靜默 fallback 到 `PrivateKey`**。僅當 `PrivateKeyFile` 未設定（空或空白）時才讀取 `PrivateKey`。
  - 啟動載入時必須實際以 ECDSA 解析並驗證私鑰為合法的 **ECDSA P-256（PKCS#8 PEM）** 私鑰，不可僅檢查字串非空，避免執行期換票才發生 500 錯誤。
  - `Enabled` 為 `false`、缺任一必要欄位（`ClientId`、`TeamId`、`KeyId`、私鑰）或私鑰驗證失敗時，比照既有提供者視同未啟用（不進提供者清單、登入／綁定端點回 404），啟動時記錄警告但不讓主機崩潰，且日誌**嚴禁**印出私鑰內容。

### 3. `form_post` 跨站回呼、`303 See Other` 與同站 `GET` 原子單次核銷
- **維持全站 `SameSite=Lax`**：不將 Session Cookie 與信任裝置 Cookie 降級為 `SameSite=None`，完整保留全站 CSRF 防護。
- **回呼端點擴充**：外部認證回呼端點 `/api/v1/auth/external/{provider}/callback` 同時接受 `GET`（既有 Google／Microsoft／LINE，維持 `302 Found`）與 `POST`（Apple `form_post`、`application/x-www-form-urlencoded`）。
- **`POST` 回呼失敗或使用者取消**：不建立完成票證，直接回傳 **`303 See Other`**（確保瀏覽器改以 `GET` 開啟目標頁而非重送 `POST`）。導向目標嚴格沿用既有 `returnUrl` 白名單（僅限 `.1111.com.tw` 絕對網址，本機／容器另允 loopback）：綁定流程失敗導回通過白名單驗證的 `returnUrl?social=error&code=failed`（未通過或無 `returnUrl` 退回會員首頁），登入流程失敗導回會員登入頁 `?social=error&code=failed`。
- **`POST` 回呼成功與 `social_callback_tickets` 資料表**：
  - 新增極短效資料表 `social_callback_tickets`（比照補填票證模式），欄位包含：主鍵／識別雜湊、提供者（`Provider`）、外部主體（`Subject`）、`Email`、`EmailVerified`、`IsPrivateEmail`、`Name`、`ReturnUrl`、`LinkMemberId`、`ExpiresAt`（建立時間 + 2 分鐘）、`ConsumedAt`。
  - 票證對外識別碼定案為 **256-bit 高熵不透明隨機碼**（資料庫以雜湊保存或比對，絕不將 `email`、`sub` 等 PII 放入 URL）。
  - `POST` 回呼驗證 OpenIddict 成功並寫入票證後，回傳 **`303 See Other`** 導向同站 **`GET /api/v1/auth/external/{provider}/callback/complete?ticket=<opaque>`**。
  - `POST /callback` 的 `303` 回應與 `GET /callback/complete` 的所有回應皆附帶 **`Cache-Control: no-store`** 與 **`Referrer-Policy: no-referrer`**，且應用程式日誌**嚴禁**印出 `ticket` 原文。
- **同站 `GET .../callback/complete` 原子核銷**：
  - 透過資料庫條件式原子更新核銷（條件須同時符合：票證雜湊相符、`Provider` 相符、`ConsumedAt IS NULL`、`ExpiresAt > @now`），確保多實例部署下嚴格單次消費並防止重放與跨提供者混用。
  - 核銷失敗、過期或重放時，一律導回會員登入頁 `social=error&code=failed`。
  - 核銷成功後，此同站 `GET` 請求已正常攜帶 `SameSite=Lax` 的 Session Cookie 與信任裝置 Cookie，接續完全共用既有的綁定流程（驗證目前登入會員與 `LinkMemberId` 一致）與登入流程（2FA、信任裝置、補填 Email、停權擋下、員工限制、登入紀錄）。
  - 過期與已核銷的 `social_callback_tickets` 紀錄納入既有背景清理工作定期清除。

### 4. Email 信任邊界、Private Relay 防護與首次授權姓名
- **嚴格資料來源**：Email 與其驗證狀態**一律只取自經 RS256 驗簽之 `id_token`**，嚴禁讀取未簽章 `form_post` 表單 `user` JSON 內的 `email`。
- **雙型別與異常值防禦**：
  - `email_verified`：同時相容 JSON 字串 `"true"`/`"false"`（不分大小寫）與布林 `true`/`false`；欄位缺失或無法解析一律視為 `false`。
  - `is_private_email`：區分「欄位缺失（視為 `false`）」與「欄位存在但無法解析（保守視為 `true`，禁止自動綁定）」；同時輔以 Email 網域是否為 `@privaterelay.appleid.com`（不分大小寫）作為縱深防禦，任一判定為 Private Relay 即禁止自動綁定。
- **建立會員與自動綁定規則**：
  - 新建無密碼會員：`email_verified == true` 時（包含 Private Relay Email）標記會員 Email 為已驗證；否則標記為未驗證。
  - 自動綁定既有會員：僅在 **`email_verified == true` 且非 Private Relay**，且符合既有 ADR 0014 全部條件（本站會員 Email 已驗證、非 LDAP 員工、無多筆大小寫衝突、未綁定同提供者其他 `sub`、非停權／未啟用）時自動綁定；否則不自動綁定，導回 `social=link-required&provider=apple`。
  - 無可用 Email（缺失、格式不合法、超過 254 字元或 `@void.invalid`）時導向既有補填 Email 流程。
- **首次授權姓名解析與容錯**：
  - 於 `POST` 回呼時讀取表單 `user` 欄位，僅解析 `name.firstName` 與 `name.lastName`；若 `user` 欄位缺失、為空白或為畸形 JSON，一律容錯略過（不中斷登入流程）。
  - 顯示名稱解析順序：`Claims.Name` → 組合 `GivenName` 與 `FamilyName`（非空值以空白連接，沿用既有 50 個 Unicode 字元截斷規則）→ 仍為空時退回 Email `@` 之前（同樣截斷 50 字元）。
  - 回訪登入不覆寫既有會員之顯示名稱；首次登入若進補填 Email 流程，沿用既有補填票證的姓名欄位保留此次姓名。

### 5. API 契約（API First）與前端整合
- **OpenAPI 規格**：
  - 社群提供者列舉（`SocialProvider`）與登入紀錄方式列舉（`LoginAttempt.method`）加入 `apple`。
  - 外部回呼路徑補充 `POST`（`application/x-www-form-urlencoded`，回 `303`）契約，並新增同站完成端點 `GET /api/v1/auth/external/{provider}/callback/complete`（查詢參數 `ticket`，回 `302`）。
  - 規格更新後一律透過既有文件建置腳本重新產出合併規格與導讀檔，不手改產出物。
- **前端會員中心（`member-web`）**：
  - 社群登入按鈕元件支援 Apple 品牌樣式，遵守 Apple Human Interface Guidelines：黑底 `#000000`、白色文字與標準 Apple 標誌 SVG `#FFFFFF`、Hover 微調（如 `#1F1F1F` 或適度透明度），並確保 loading／disabled 狀態維持清晰對比度；按鈕文字採「使用 Apple 登入」。
  - 同步於前端社群提供者型別、已綁定外部身分清單名稱對照、社群登入回呼提示名稱對照與登入紀錄方式名稱對照補上 `apple` → `Apple`。
- **領域與架構文件**：Apple 特有架構決策（單一路徑＋即時 5 分鐘 ES256 `client_secret`、`form_post` 同站 `303` 跳轉與 `social_callback_tickets`、Private Relay 信任邊界、S2S Notification 評估）已收錄於 ADR 0014；`GLOSSARY.md` 不新增詞彙（僅於 `External Identity` 範例補上 Apple）。

## Testing Decisions

- **好測試的原則**：只驗證外部可觀察行為（HTTP 狀態碼、重新導向網址與安全標頭、Cookie、資料庫狀態、前端渲染），不測內部實作細節。
- **最高測試接縫（沿用既有接縫，不新增接縫）**：
  1. **後端整合測試接縫**：會員中心 API 的 `WebApplicationFactory` ＋ Testcontainers PostgreSQL ＋行程內假 OIDC 提供者（不連真實 Apple 伺服器）。
  2. **前端與跨服務驗證接縫**：前端靜態型別檢查與建置，搭配既有隔離 compose 環境的 Playwright 瀏覽器 E2E 測試。
- **假 OIDC 提供者擴充**：在維持既有 Google／Microsoft／LINE 預設行為的前提下，擴充支援：
  - `response_mode=form_post`：產生 `application/x-www-form-urlencoded` 表單欄位（`code`、`state`、選用首次授權 `user` JSON，或取消時之 `error=user_cancelled_authorize`、`state`），讓測試以真實 `POST` 呼叫回呼端點。
  - Token 端點 ES256 `client_secret` JWT 驗證：以對應 ECDSA P-256 公鑰驗簽，並檢核 `kid == KeyId`、`iss == TeamId`、`sub == ClientId`、`aud == Issuer（去尾斜線）`、`exp - iat == 5 分鐘`。
  - 控制 `id_token` 中 `email_verified` 與 `is_private_email` 的值與 JSON 型別（字串 `"true"`/`"false"`、布林 `true`/`false`、異常字串或省略），以及可省略 `email`。
- **後端 BDD 必測情境（沿用既有社群登入 BDD 套件結構）**：
  1. **設定註冊與 Fail-Closed**：有效 `PrivateKeyFile` 與 `PrivateKey`（含字面 `\n`）啟用 `apple` 時主機正常啟動、提供者清單含 `apple`、授權請求帶 `scope=openid email name` 與 `response_mode=form_post`；缺必要欄位、私鑰格式無效、或 `PrivateKeyFile` 讀檔失敗（即使同時設有有效 `PrivateKey` 亦不靜默回退）時皆 Fail-Closed（端點回 404）。
  2. **首次 `form_post` 登入與首次授權姓名**：驗證 `/token` 收到合法 5 分鐘 ES256 `client_secret` JWT；`POST /callback` 回 `303` 且帶 `Cache-Control: no-store`、`Referrer-Policy: no-referrer`、URL 不含 PII；同站 `GET /callback/complete` 核銷後建立無密碼會員、姓名取自首次授權 `user` JSON、Email 標記已驗證、登入紀錄方式為 `apple`。
  3. **表單 `user` 容錯與禁止信任 `user.email`**：`user` 為畸形 JSON 時容錯略過不中斷登入；表單 `user.email` 與 `id_token` 不一致（或 `id_token` 無 `email` 但 `user.email` 有值）時，系統嚴格只採 `id_token` 之 Email，不採信 `user.email`。
  4. **回呼票證單次核銷與防重放**：重放已核銷票證、過期票證、跨提供者票證或偽造票證呼叫 `GET /callback/complete`，皆導回登入頁 `social=error&code=failed` 且不建立 Session。
  5. **使用者取消 `form_post` 回呼與 `returnUrl` 白名單**：提供者回傳 `error=user_cancelled_authorize` 時，`POST /callback` 直接回 `303` 導回登入頁（或通過白名單驗證的發起綁定頁）`social=error&code=failed`，不建立完成票證，且惡意 `returnUrl` 不得造成開放重新導向。
  6. **Email 信任與 Private Relay 邊界（含字串與布林型別）**：
     - 真實已驗證 Email（分別測試字串 `"true"` 與布林 `true`，且 `is_private_email` 為 `"false"`／`false`／缺失）碰撞本站已驗證會員 → 自動綁定並登入。
     - Private Relay Email（`is_private_email` 為 `"true"`／`true`／異常字串，或網域屬 `@privaterelay.appleid.com`）無對應會員 → 建立無密碼會員且 Email 標記已驗證；碰撞本站既有會員 → 永不自動綁定，導回 `social=link-required&provider=apple`。
     - `email_verified` 為 `"false"`／`false`／缺失 → 不自動綁定，新建會員 Email 標記未驗證。
     - 無可用 Email → 導向補填 Email 流程，並保留首次授權帶入之姓名。
  7. **回訪登入不覆寫姓名**：二次登入不再傳 `user` 欄位，直接以 `(apple, sub)` 登入，既有會員顯示名稱維持不變。
  8. **跨站 `form_post` 下的綁定流程、2FA 信任裝置與安全回歸**：
     - 已登入會員發起綁定 Apple，經 `POST /callback`（不帶 Session Cookie）`303` 轉同站 `GET /callback/complete`（帶 `SameSite=Lax` Session Cookie）成功綁定；解除綁定（需密碼＋軟刪除）與停權／LDAP 員工擋下回歸驗證。
     - 已啟用 2FA 且持有 `SameSite=Lax` 信任裝置 Cookie 的會員以 Apple 登入，經 `303` 轉同站 `GET` 後可正確讀取信任裝置 Cookie 略過第二步；無信任裝置時正常要求第二步。
- **前端與回歸驗證**：
  - 前端型別檢查與建置驗證（`vue-tsc`、`vite build`）。
  - 於隔離 compose 環境的 Playwright E2E 補充 Apple 登入按鈕品牌樣式／文案驗證，並於併回前執行全方案後端測試與隔離 E2E 回歸。

## Out of Scope

- Apple Server-to-Server Notification Endpoint（`consent-revoked`、`account-delete`、`email-disabled`、`email-enabled`）：本階段僅提供 Web 瀏覽器登入、非原生 iOS App，無 App Store Review 強制要求；未來上架原生 iOS App 或需即時同步提供者端撤銷事件時另立工單。
- 原生 iOS App 的 `ASAuthorizationAppleIDProvider` Token 直接交換端點。
- Facebook 社群登入（後續階段處理）。
- 開發者後台（Developer Portal）與管理後台（Admin Console）專屬社群登入流程。
- 自動化測試連向真實 Apple 伺服器，或自動化申請 Apple Developer Services ID、`.p8` 私鑰與 SPF/DKIM 寄信網域設定。
- 修改 ADR 0014 已定之核心社群登入機制（如身分唯一鍵、無密碼會員設定密碼流程、軟刪除策略、2FA 與信任裝置規則、員工禁用社群登入）。

## Further Notes

- **維運部署前置作業**：於正式環境啟用 Apple 登入前，維運須在 Apple Developer Console 建立 Services ID（設定 Return URL 為 `https://<identity-api-host>/api/v1/auth/external/apple/callback`）、核發 Sign in with Apple Key（`.p8` 檔案並透過 `Social__Apple__PrivateKeyFile` 掛載），並於 **Sign in with Apple for Email Communication** 註冊本站寄信網域與 SPF/DKIM，確保系統寄往 `@privaterelay.appleid.com` 的驗證碼與通知信可正常送達。
- **純 HTTP 本機／E2E 環境提醒**：OpenIddict Client 的 Correlation Cookie 預設為 `SameSite=None`；若未來於真實瀏覽器對純 HTTP（非 HTTPS）環境進行跨站 `POST`（`form_post`）E2E 驗證，現代瀏覽器會依規範拒收未帶 `Secure` 的 `SameSite=None` Cookie，因此跨站 `form_post` 真實瀏覽器測試須於 HTTPS 或同站測試環境進行。
- **完成後同步**：實作完成後，須同步更新社群登入進度交接文件（標示 Apple 完成狀態與 `Social__Apple__*` 維運設定說明）並執行文件建置腳本同步所有產出物。
