# Auth Platform 核心狀態機總覽

> **一句話定位**：本文件彙整 Auth Platform 全平台 12 組核心領域狀態機的狀態值、轉換條件、HTTP 錯誤碼與資料庫鎖定行為，以現行 `HEAD` 程式碼為事實基準。

---

## 核心狀態機總覽與實作缺口對照

| 編號 | 狀態機領域 | 對應資料表 / 儲存位置 | 狀態值 / 衍生模型 | 核心安全不變量 | 已知實作邊界或差異註記 |
|---|---|---|---|---|---|
| **一** | 會員帳號與登入退避 | `members`（`MemberStatus`）、`login_throttles`、`login_backoffs` | `Pending` / `Active` / `Suspended`；`Normal` / `Counting` / `Waiting` / `Disabled` | 第 4 次起退避（`429`）；累計 100 次停用密碼登入（`403`） | `Pending` 僅為 #117 以前的存量帳號 |
| **二** | OAuth Client Secret 雙金鑰 | `openiddict_applications.properties["client_secrets"]` | `Active` / `Expiring (24h)` / `Expired` / `Revoked` | 未過期且未撤銷金鑰最多 2 把，輪替時新舊並存 24h | 轉為 `Public` Client 時整批移除 `client_secrets` |
| **三** | S2S API Key | `developer_api_keys`（`ApiKey`） | `Active` / `Expired` / `Revoked` | HMAC 驗簽雙重檢查：Key 與所屬 App 皆須為 `Active`（`±5m`） | 撤銷不可逆；管理員緊急斷路會整批寫入 `RevokedAt` |
| **四** | 應用專案與審核申請單 | `developer_applications` + `openiddict_applications.properties` | `PendingReview` / `Active` / `Rejected` / `Suspended` | 僅 `Active` 可發 Secret / API Key；`Suspended` 單交易全作廢 | 四狀態（`Rejected` 可編輯重送 `resubmit`） |
| **五** | OAuth Token & Authorization | `openiddict_tokens` + `openiddict_authorizations` | Token: `valid` / `redeemed` / `expired` / `revoked`；Auth: `valid` / `revoked` | `ReuseLeeway = 0`，重用已 `redeemed` 的 RT 立即家族全撤 | Access Token（15m）為無狀態 RS256 JWT，不寫入資料表 |
| **六** | 一次性驗證憑證 | `verification_tokens` + `sms_otps` | Email: `Active` / `Used` / `Expired`；SMS: `Active` / `Consumed` / `MaxAttempts` / `Expired` | 發新碼先作廢同用途舊碼；60s 冷卻；SMS 錯誤 5 次鎖死 | `SmsOtpPurpose.Login` / `PasswordReset` 尚未開通驗證端點 |
| **七** | Transactional Outbox 寄信 | `outbox_messages`（`OutboxMessage`） | `Pending` / `Retrying` / `Processed` / `Exhausted` | 與業務請求同 DB 交易原子寫入；寄信前先存次數，指數退避 `2^n` 秒（上限 1 小時）；通知類最多 35 次（約 24 小時）、時效類 5 次 | `RetryCount` 或 `AttemptCount` 達 `MaxRetries` 後 Worker 停止撈取，不自動刪除 |
| **八** | Consent Ticket ＋ 已連結授權 | Data Protection + `_consumed`；`openiddict_authorizations`（`Permanent`） | Ticket: `Issued` / `Approved` / `Denied` / `Expired`；授權: `valid` / `revoked` | Consent Ticket 效期 5 分鐘且 `TryConsume` 記憶體單次消費 | 撤銷已連結應用會一併撤銷該授權與其下所有 Token |
| **九** | 登入會話 | `sessions`（`Session`） | `Active` / `Revoked` / `Expired` | 每次請求查詢未撤銷；滑動 14 天、絕對上限 30 天；行動端以 `sid` 對應 | 第三方 Token 同樣綁定 Session（ADR 0018） |
| **十一** | 社群身分與補填票證 | `external_identities` + `social_signup_tickets` | 身分：`Linked` / `Unlinked`；票證：`Issued` / `CodeSent` / `Used` / `Expired` | 身分以（提供者, sub）為準；解除採軟刪除，已解除的社群帳號不得自動綁回；票證 15 分鐘單次且綁定發起瀏覽器；驗證碼錯 5 次作廢 | 解除需目前密碼；已登入會員可重新啟用或轉移已解除的身分 |
| **十二** | 平台角色 | `members.role` | `member` / `employee` / `admin` / `super_admin` | 角色異動時刷新 `SecurityStamp` 並撤銷全部 Session；併發時至少保留一位啟用中的超級管理員 | 可反覆升降；異動前的 Token 不會恢復 |
| **十** | 2FA 登入挑戰 | 待驗證票證 | `Challenge Pending` / `Session Issued` / `Voided` / `Expired` | 密碼通過前後皆不發登入狀態；第二因子失敗與密碼失敗共用退避與累計 | 同一會員同時只有一張有效票證；會員自行改／重設密碼不作廢票證，管理員重設員工密碼則會 |

---

## 一、會員帳號生命週期與登入防暴力破解（MemberStatus & LoginBackoff）

會員體系由兩個緊密關聯卻獨立儲存的狀態模型構成：
1. **帳號生命週期（`MemberStatus`）**：追蹤會員帳號狀態（`Active = 1` ⇄ `Suspended = 2`，以及 `#117` 以前遺留的 `Pending = 0`）。自 `#117` 起採「先驗證 Email 再設密碼」兩步註冊：`POST /api/v1/auth/register` 僅受理 Email 並寄出註冊驗證信（不建會員、不洩漏帳號是否存在），完成註冊 `POST /api/v1/auth/register/complete` 才建立 `Active` 會員（存量 `Pending` 則於此時更新為 `Active`；若存量 `Pending` 呼叫 `POST /api/v1/auth/forgot-password`，`#156` 亦改寄註冊驗證信且共用 60 秒註冊冷卻）。`POST /api/v1/auth/verify-email` 僅服務 LDAP 員工信箱驗證。
2. **登入防暴力破解（`LoginBackoffPolicy`）**：`login_backoffs` 記帳號＋來源 IP 的退避，`login_throttles` 記跨 IP 累計與停用；`LoginGuard` 在帳號列鎖內完成判斷、比對與計數。規格見 `docs/specs/login-backoff.md`。

> **實作註記**：首次啟動的初始設定（`FirstAdminSetupHandler`）可直接建立 `Active` 超級管理員，或把 `Pending` 會員升級並啟用；`super_admin` 透過 `POST /api/v1/admin/employees` 建立員工帳號時亦直接為 `Active`（Email 未驗證）；`admin`／`super_admin` 可透過 `POST /api/v1/admin/members/suspensions` 與 `POST /api/v1/admin/members/reinstatements` 停權／復權非管理員帳號（`Active ⇄ Suspended`，`Pending` 不可停權）。

<!-- diagram: sm-01-member-account-lockout | 會員帳號生命週期與登入退避狀態機 -->
```mermaid
stateDiagram-v2
  state "會員帳號生命週期 (MemberStatus)" as Account {
    [*] --> Active: POST /api/v1/auth/register + /register/complete
    Pending --> Active: POST /api/v1/auth/register/complete (存量 Pending 啟用)
    [*] --> Active: POST /api/v1/setup/admin (第一位超級管理員)
    Pending --> Active: POST /api/v1/setup/admin (升級既有會員)
    Active --> Suspended: POST /api/v1/admin/members/suspensions
    Suspended --> Active: POST /api/v1/admin/members/reinstatements
  }

  state "登入退避與停用 (LoginBackoffPolicy)" as Backoff {
    [*] --> Normal
    Normal --> Counting: 密碼或第二因子錯誤
    Counting --> Waiting: 同 IP 第 4 次起 (401 附 retryAfterSeconds)
    Waiting --> Counting: 等待期滿
    Counting --> Normal: 登入成功
    Counting --> Disabled: 跨 IP 累計 100 次 (403)
    Disabled --> Normal: 重設密碼
  }
```

### 狀態轉換表

| 所屬模型 | 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用（DB 鎖 / 稽核 / 通知） | 程式碼位置 |
|---|---|---|---|---|---|---|
| `MemberStatus` | `[*]` | `POST /api/v1/auth/register` | 僅受理 Email（已有帳號改寄通知信，一律回 `200` 固定訊息） | `[*]`（不建會員） | 建立 `RegistrationToken`（24h）＋60 秒冷卻＋`OutboxMessage` | `apps/identity-api/Handlers/RegisterMemberHandler.cs` |
| `MemberStatus` | `[*]` / `Pending` | `POST /api/v1/auth/register/complete` | Token 有效且 Email 非已啟用／停權（否則回 `409`） | `Active` (`1`) | 建立 `Active` 會員（或更新存量 `Pending`），寫入 `EmailVerifiedAt` 與 `PasswordChangedAt` | `apps/identity-api/Handlers/CompleteRegistrationHandler.cs` |
| `MemberStatus` | `[*]` | `POST /api/v1/admin/employees` | `super_admin` 已啟用 2FA、目前密碼正確、Email 未重複（或指定作廢未驗證一般帳號） | `Active` (`1`) | 建立 `Active` 員工帳號（`role=employee`、`auth_source=ldap`、`EmailVerifiedAt=null`）並寫入 `member.ldap_create` | `apps/identity-api/Handlers/CreateEmployeeHandler.cs` |
| `MemberStatus` | `Active` (LDAP) | `POST /api/v1/auth/verify-email` | `EmployeeEmailVerification` Token 有效（舊 `EmailVerification` 回 `410`） | `Active` (`1`) | 僅寫入 `EmailVerifiedAt = now` 並核銷 Token | `apps/identity-api/Handlers/VerifyEmailHandler.cs` |
| `MemberStatus` | `[*]` / `Pending` / `Active` | `POST /api/v1/setup/admin` | 沒有任何超級管理員且啟動權杖正確；既有會員須通過密碼驗證且未停權 | `Active` (`1`) | 寫入 `Role = "super_admin"`、`audit_logs`（`admin.bootstrap`）；升級時刷新 `SecurityStamp` 並撤銷全部 Session | `apps/identity-api/Handlers/FirstAdminSetupHandler.cs` |
| `MemberStatus` | `Active` | `POST /api/v1/admin/members/suspensions` | 操作者為啟用中 `admin` 或 2FA 已啟用 `super_admin`、對象為非管理員且為 `Active`（`Pending` 回 `409`） | `Suspended` (`2`) | 鎖定會員列 → 應用列；刷新 `SecurityStamp`、撤銷 Session／授權／Token／信任裝置／未用權杖、`Active` 應用連帶斷路、`audit_logs`（`member.disable`＋`application.suspend`）與 Outbox 通知信 | `apps/identity-api/Handlers/MemberSuspensionHandler.cs` |
| `MemberStatus` | `Suspended` | `POST /api/v1/admin/members/reinstatements` | 操作者為啟用中 `admin` 或 2FA 已啟用 `super_admin`、對象為非管理員且為 `Suspended` | `Active` (`1`) | 恢復會員狀態（**不自動恢復**停用中應用，回應列出清單）、寫入 `audit_logs`（`member.enable`）與 Outbox 通知信 | `apps/identity-api/Handlers/MemberSuspensionHandler.cs` |
| `LoginBackoff` | `Normal` / `Counting` | 密碼或第二因子錯誤 | 同 IP 第 1～3 次 | `Counting` | 累計 `login_backoffs` 與 `login_throttles` | `apps/identity-api/Security/LoginGuard.cs` |
| `LoginBackoff` | `Counting` | 第 4 次起失敗 | 5 秒／30 秒／5 分鐘 | `Waiting` | 回應附 `retryAfterSeconds`；等待中回 `429` 不比對 | `apps/identity-api/Domain/LoginBackoffPolicy.cs` |
| `LoginBackoff` | `Waiting` | 時間經過 | 等待期滿 | `Counting` | 閒置 24 小時後該 IP 重新起算 | `apps/identity-api/Domain/LoginBackoffPolicy.cs` |
| `LoginBackoff` | `Counting` | 失敗 | 帳號累計達 100 次 | `Disabled` | 作廢第二步票證、寄通知信；之後回 `403` | `apps/identity-api/Security/LoginGuard.cs` |
| `LoginBackoff` | `Counting` / `Waiting` | 登入成功 | 完整登入（含第二步） | `Normal` | 帳號累計與該 IP 退避歸零 | `apps/identity-api/Security/LoginGuard.cs` |
| `LoginBackoff` | `Disabled` | 重設／設定密碼 | — | `Normal` | 清除停用與所有 IP 退避 | `apps/identity-api/Security/LoginGuard.cs` |

---

## 二、OAuth Client Secret 雙金鑰平滑輪替生命週期（Client Secret Lifecycle）

為支援第三方與內部微服務執行零停機密鑰輪替，Auth Platform 將機密型（`Confidential`）Client 的密鑰陣列序列化存放於 `openiddict_applications.properties["client_secrets"]`（`ClientSecretSet`），由 `MultiSecretApplicationManager` 逐一驗證任何有效金鑰：
- 每個 OAuth Client 同一時間**最多允許 2 把尚未過期且未撤銷的金鑰**（`Active` + `Expiring` 合計 `< 2` 才允許再開第 2 把）。
- 當已存在 `Active`（無到期日）或到期日晚於寬限期之金鑰，開發者發行第 2 把新 Secret 時，系統會自動替舊金鑰寫入 `ExpiresAt = now + gracePeriod`（預設 **24 小時**），進入 `Expiring` 過渡期，讓線上的舊部署與新版部署同時並存驗證。

<!-- diagram: sm-02-client-secret-rotation | OAuth Client Secret 雙金鑰平滑輪替狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> Active: POST /api/v1/applications/{id}/oauth-client/secrets
  Active --> Expiring: 發行新 Secret 時自動寫入 ExpiresAt (預設 24h 寬限期)
  Expiring --> Expired: 時間經過 now >= ExpiresAt
  Active --> Revoked: DELETE .../oauth-client/secrets/{secretId}
  Expiring --> Revoked: DELETE .../oauth-client/secrets/{secretId}
```

### 狀態轉換表

| 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用（DB 鎖 / 稽核 / 通知） | 程式碼位置 |
|---|---|---|---|---|---|
| `[*]` | `POST /api/v1/applications/{id}/oauth-client/secrets` | 應用須為 `Active`、`ClientType == Confidential`、未過期有效金鑰數 `< 2` | `Active`（`RevokedAt=null, ExpiresAt=null`） | 先以 `FOR SHARE` 鎖應用列再檢查狀態；產生高熵隨機明文密鑰（僅此回應顯示一次），儲存雜湊進 `client_secrets`；同一交易寫稽核 `application.secret_issue`（寫入失敗回 `503`，變更一併取消） | `apps/developer-api/Controllers/OAuthClientController.cs` |
| `Active` | 同 Client 再次呼叫 `POST .../oauth-client/secrets` | 既有金鑰 `RevokedAt == null` 且無 `ExpiresAt`（或晚於 `now + 24h`） | `Expiring` | 自動將既有有效金鑰押上 `ExpiresAt = now + gracePeriod`，新舊雙金鑰同效 | `apps/auth-shared/ClientSecrets/ClientSecretSet.cs` |
| `Expiring` | 時間推移（無 API 呼叫） | `now >= ExpiresAt` | `Expired` | API 計算衍生狀態為 `"Expired"`；`MultiSecretApplicationManager` 拒絕驗簽 | `apps/developer-api/Controllers/OAuthClientController.cs`, `MultiSecretApplicationManager.cs` |
| `Active` / `Expiring` | `DELETE /api/v1/applications/{id}/oauth-client/secrets/{secretId}` | 該 Secret 所屬應用歸屬開發者本人（`404` 若不存在） | `Revoked` | 先以 `FOR UPDATE` 鎖應用列；寫入 `RevokedAt = now`（不可逆）；即時拒絕所有帶該舊密鑰的換票請求；同一交易寫稽核 `application.secret_revoke`（寫入失敗回 `503`，變更一併取消） | `apps/developer-api/Controllers/OAuthClientController.cs` |
| 整批清除 | `PUT /api/v1/applications/{id}/oauth-client` | 將 `ClientType` 由 `Confidential` 改為 `Public`（應用不可為 `PendingReview`） | 屬性移除 | 整個 `openiddict_applications.properties["client_secrets"]` 遭到清除；同一交易寫稽核 `application.oauth_config_update`（含清除組數 `clearedSecrets`）（寫入失敗回 `503`，變更一併取消） | `apps/developer-api/Repositories/OAuthClientRepository.cs` |

---

## 三、S2S API Key 生命週期（API Key Lifecycle）

針對無固定來源 IP 的伺服器對伺服器（S2S / M2M）整合，開發者可為已核准的應用申請多把 HMAC-SHA256 API Key（存放於 `developer_api_keys`）。
API 回應衍生狀態（`ApiKeyContracts.cs`）分為 `Active`、`Expired` 與 `Revoked`，且於 HMAC 驗簽時除了確認金鑰本身未撤銷、未過期與請求時間戳 `X-Timestamp` 位於 `±5 分鐘` 時間窗外，還會**連動檢查所屬 `DeveloperApplication.Status == Active`**。

<!-- diagram: sm-03-api-key-lifecycle | S2S API Key 生命週期狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> Active: POST /api/v1/applications/{id}/api-keys
  Active --> Expired: 時間經過 now >= ExpiresAt (可選填效期)
  Active --> Revoked: DELETE .../api-keys/{keyId} 或管理員斷路 TripAsync
```

### 狀態轉換表

| 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用（DB 鎖 / 稽核 / 通知） | 程式碼位置 |
|---|---|---|---|---|---|
| `[*]` | `POST /api/v1/applications/{id}/api-keys` | 所屬應用狀態必須為 `Active`（`PendingReview`/`Rejected`/`Suspended` 皆禁止） | `Active` | 寫入 `developer_api_keys`（含 Secret Hash 與可選 `ExpiresAt`），明文 Secret 僅回應一次；同一交易寫稽核 `application.api_key_issue`（寫入失敗回 `503`，變更一併取消） | `apps/developer-api/Controllers/ApiKeysController.cs` |
| `Active` | 時間推移（若有設 `ExpiresAt`） | `RevokedAt == null && ExpiresAt <= now` | `Expired` | API 回應衍生狀態 `"Expired"`；`FindActiveByApiKeyAsync` 查詢自動排除 | `apps/developer-api/Contracts/ApiKeyContracts.cs`, `ApiKeyRepository.cs` |
| `Active` | `DELETE /api/v1/applications/{id}/api-keys/{keyId}` | 金鑰尚未撤銷且屬於該開發者應用 | `Revoked` | 先以 `FOR UPDATE` 鎖應用列；寫入 `RevokedAt = now`（不可逆）；同一交易寫稽核 `application.api_key_revoke`（寫入失敗回 `503`，變更一併取消） | `apps/developer-api/Controllers/ApiKeysController.cs` |
| `Active` | `PUT /api/v1/applications/{applicationId}/field-consents` | 限應用擁有者；縮減/移除立即生效，擴張/改目的進 `FieldChangeStatus=PendingReview`（混合變更時縮減部分立即套用至生效中設定） | `Active` | 生效設定立即更新（縮減）或寫入待審變更，原授權與既有 Token 不中斷 | `apps/developer-api/Controllers/ApplicationsController.cs` |
| `Active` | `PUT /api/v1/admin/applications/{applicationId}/field-changes/review` | 管理員；限 `FieldChangeStatus=PendingReview`；`reviewVersion` 必填（`400`）且須與鎖內目前內容相符（否則 `409 stale-review-version`） | `Active` | 核准取代生效設定（新增必要/目的變更觸發下次登入重同意）；退件保留當下生效中設定（已移除的欄位不恢復）並寫 `audit_logs` | `apps/admin-api/Controllers/AdminApplicationsController.cs`, `ApplicationStatusService.cs` |
| `Active` | `PUT /api/v1/admin/applications/{id}/status`（`Suspended`），或擁有者被停權（`POST /api/v1/admin/members/suspensions`） | 緊急斷路器 | `Revoked` | `ApplicationCircuitBreaker.TripAsync` 在同一交易批次將該應用所有未撤銷 Key 寫入 `RevokedAt` | `apps/auth-shared/ApplicationCircuitBreaker.cs` `TripAsync` |

---

## 四、應用專案與審核申請單生命週期（Application / Review Workflow）

本狀態機為四狀態申請單審核退件工作流。`ApplicationStatus` 共有四種狀態，並與 `openiddict_applications.properties` 的 `pending_approval`、`suspended` 雙旗標及 `MultiSecretApplicationManager` 嚴格連動：
- **新建即待審（`PendingReview`）**：建立應用同時建立 OAuth Client 並寫入 `pending_approval = true`，開發者端編輯與管理操作全面鎖定（回 `409 Conflict`），`identity-api`（OAuth 端點） 亦拒絕所有授權與換票請求。
- **退件可修重送（`Rejected`）**：管理員退件（必填 `Reason`）維持 `pending_approval = true` 並由 identity-api 寄送退件通知信；開發者收到退件後可編輯應用基本資料與 OAuth 設定，再呼叫 `POST .../resubmit` 清空前次 `ReviewComment` 重新送審。
- **上線後欄位變更分流（`FieldChangeStatus`）**：`Active` 應用縮減／移除會員資料欄位時**立即生效不需重審**；擴張變更（新增欄位、選填改必要、變更使用目的）則進入 `PendingReview`，審核期間維持 `Active` 並照原生效設定運作（同時縮減與擴張的混合變更時，縮減部分立即套用至生效中設定，擴張部分留待審核），待管理員核准或退件。
- **只有 `Active` 可發行金鑰**：無論 OAuth Client Secret 或 S2S API Key，皆強制要求 `ApplicationStatus.Active`。
- **緊急斷路不可逆作廢（`Suspended`）**：僅可從 `Active` 切換為 `Suspended`（`PendingReview` 直接停用回 `409 Conflict`，不核准請改用退件）。呼叫端在交易內先鎖擁有者會員列、再以 `SELECT ... FOR UPDATE` 鎖應用列，然後由 `TripAsync`（本身不鎖列）於同一交易作廢全部 API Key、OpenIddict Authorizations 與 Tokens；日後即使復原為 `Active`，已作廢憑證**不會復原**。

<!-- diagram: sm-04-application-review | 應用專案與審核申請單四狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> PendingReview: POST /api/v1/applications (設 pending_approval=true)
  PendingReview --> Active: PUT status=Active (擁有者須 Active；application.approve + 核准信)
  PendingReview --> Rejected: PUT status=Rejected (Reason 必填 + 退件信)
  Rejected --> PendingReview: POST /api/v1/applications/{id}/resubmit (清空 ReviewComment)
  Active --> Active: 欄位變更分流 (縮減直生 / 擴張進 FieldChangeStatus=PendingReview)
  Active --> Suspended: PUT status=Suspended (單交易作廢全憑證)
  Suspended --> Active: PUT status=Active (擁有者須 Active；application.activate, 舊憑證不復原)
```

### 狀態轉換表

| 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用（DB 鎖 / 稽核 / 通知） | 程式碼位置 |
|---|---|---|---|---|---|
| `[*]` | `POST /api/v1/applications` | 已登入開發者 | `PendingReview` (`1`) | 同步建 `openiddict_applications` 並寫入 `pending_approval = true`；鎖定編輯 | `apps/developer-api/Controllers/ApplicationsController.cs`, `OAuthClientRepository.cs` |
| `PendingReview` | `PUT /api/v1/admin/applications/{id}/status`（`Active`） | 管理員（`admin_api` + `role=admin` 或 `super_admin`）；非同狀態；`reviewVersion` 必填（`400`）且須相符（否則 `409 stale-review-version`）；擁有者須 `Active`（否則 `409 owner-suspended`） | `Active` (`0`) | 清除 `pending_approval`/`suspended`；寫 `ReviewComment`/`ReviewedAt`、`audit_logs`（`application.approve`），同交易將核准信寫入 `outbox_messages` | `apps/admin-api/Services/ApplicationStatusService.cs` `ChangeAsync` |
| `PendingReview` | `PUT /api/v1/admin/applications/{id}/status`（`Rejected`） | `Reason` 必填（400）；`reviewVersion` 必填（`400`）且須相符（否則 `409 stale-review-version`）；限 `PendingReview`（他態轉入回 409） | `Rejected` (`3`) | 維持 `pending_approval=true`；寫 `ReviewComment`/`ReviewedAt`、`audit_logs`（`application.reject`），同交易將退件信寫入 `outbox_messages` | `apps/admin-api/Services/ApplicationStatusService.cs` `ChangeAsync`, `StatusChangeRequestValidator.cs` |
| `Rejected` | `POST /api/v1/applications/{id}/resubmit` | 僅限 `Rejected` 狀態且應用歸屬該開發者（他態回 409） | `PendingReview` (`1`) | 先以 `FOR UPDATE` 鎖應用列再檢查狀態；清空前次 `ReviewComment`、更新 OAuth Client 設定並維持 `pending_approval = true` | `apps/developer-api/Controllers/ApplicationsController.cs` |
| `Active` | `PUT /api/v1/applications/{applicationId}/field-consents` | 限應用擁有者；縮減/移除立即生效，擴張/改目的進 `FieldChangeStatus=PendingReview`（混合變更時縮減部分立即套用至生效中設定） | `Active` | 生效設定立即更新（縮減）或寫入待審變更，原授權與既有 Token 不中斷 | `apps/developer-api/Controllers/ApplicationsController.cs` |
| `Active` | `PUT /api/v1/admin/applications/{applicationId}/field-changes/review` | 管理員；限 `FieldChangeStatus=PendingReview`；`reviewVersion` 必填（`400`）且須相符（否則 `409 stale-review-version`） | `Active` | 核准取代生效設定（新增必要/目的變更觸發下次登入重同意）；退件保留當下生效中設定（已移除的欄位不恢復）並寫 `audit_logs` | `apps/admin-api/Controllers/AdminApplicationsController.cs`, `ApplicationStatusService.cs` |
| `Active` | `PUT /api/v1/admin/applications/{id}/status`（`Suspended`） | `Reason` 必填（400）；僅限 `Active`（`PendingReview` 轉入回 409）；忽略 `reviewVersion` | `Suspended` (`2`) | 鎖擁有者會員列（`FOR SHARE`）→ 應用列（`FOR UPDATE`）後執行 `TripAsync`：撤銷全 `developer_api_keys`、`openiddict_authorizations`、`openiddict_tokens`，設 `suspended=true`，寫 `application.suspend` | `apps/admin-api/Services/ApplicationStatusService.cs` `ChangeAsync`, `apps/auth-shared/ApplicationCircuitBreaker.cs` `TripAsync` |
| `Active` | `POST /api/v1/admin/members/suspensions`（擁有者停權） | 僅擁有者的 `Active` 應用 | `Suspended` (`2`) | 鎖擁有者會員列 → 應用列（`FOR UPDATE`）後執行 `TripAsync`，寫 `application.suspend` | `apps/identity-api/Handlers/MemberSuspensionHandler.cs` |
| `Suspended` | `PUT /api/v1/admin/applications/{id}/status`（`Active`） | 不可由 `Rejected` 切出（409）；不可設為 `PendingReview`（400）；`reviewVersion` 可省略（有帶仍會比對）；擁有者須 `Active`（否則 `409`） | `Active` (`0`) | 清除 `pending_approval` 與 `suspended`，寫 `audit_logs`（`application.activate`）；**舊金鑰與 Token 不復原** | `apps/admin-api/Services/ApplicationStatusService.cs` `ChangeAsync` |

---

## 五、OAuth Token 與 Authorization 家族連動生命週期（OpenIddict RTR）

授權核心採用 OpenIddict 管理兩張關聯生命週期表（Access Token 為 **15 分鐘無狀態 RS256 JWT**，不寫入資料庫）：
1. **`openiddict_tokens`（Authorization Code 1m / Refresh Token 30d）**：支援 `valid` → `redeemed`（一次性消耗或 Refresh Token Rotation 換發新 RT）、`expired`、`revoked`。
2. **`openiddict_authorizations`（`AdHoc` 第一方隱式 / `Permanent` 第三方明確授權）**：支援 `valid` → `revoked`。

因為 `identity-api`（OAuth 端點） 明確設定 `ReuseLeeway = TimeSpan.Zero`（零寬限期），任何已標記為 `redeemed` 的歷史 Refresh Token 一旦遭到再次提交，OpenIddict 會立刻觸發安全警報：**不僅拒發新票，還會跨區將同一個 `authorization_id` 家族底下所有有效 Token 與 Authorization 本體整批轉為 `revoked`**。

<!-- diagram: sm-05-oauth-token-authorization | OAuth Token 與 Authorization 家族連動狀態機 -->
```mermaid
stateDiagram-v2
  state "OpenIddict Token (AuthCode 1m / RefreshToken 30d)" as Token {
    [*] --> valid: /connect/authorize 或 /connect/token 簽發
    valid --> redeemed: Code 換票或 RTR 輪替發新 RT
    valid --> expired: 時間超過 expiration_date
    valid --> revoked: /connect/revocation、密碼異動、帳號管理、撤銷授權或緊急斷路
    redeemed --> revoked: 重用已兌換 RT (ReuseLeeway=0) → 同家族 valid Token 全撤
  }

  state "OpenIddict Authorization (AdHoc / Permanent)" as Auth {
    [*] --> auth_valid: Implicit 授權或 Consent 核准建立
    auth_valid --> auth_revoked: RTR 重放、解除已連結應用、登出所有裝置、停權、作廢占用 Email 的帳號、緊急斷路
  }
```

### 狀態轉換表

| 所屬表 | 起點狀態 | 觸發事件 / 操作 | 前置條件 / 策略 | 目標狀態 | 副作用（家族連動 / 跨服務SQL） | 程式碼位置 |
|---|---|---|---|---|---|---|
| `openiddict_tokens` | `[*]` | `/connect/authorize` 或 `/connect/token` | `Member` 為 `Active` 且 `Application` 未 `pending_approval`/`suspended` | `"valid"` | 寫入 AuthCode（1m）或 Refresh Token（30d） | `apps/identity-api/OAuth/OAuthServerExtensions.cs`（Token 效期設定）, `OAuth/Controllers/AuthorizationController.cs`, `TokenController.cs` |
| `openiddict_tokens` | `"valid"` | AuthCode 換票或 Refresh Token 輪替（RTR） | 原 Token 尚未過期且未撤銷 | `"redeemed"` | 寫入 `redemption_date`；若為 RT 則同時簽發一把新的 `"valid"` Refresh Token | `apps/identity-api/OAuth/OAuthServerExtensions.cs`（Token 效期設定）, `TokenController.cs` |
| `openiddict_tokens` | `"valid"` | 超過 `expiration_date` | AuthCode 逾 1m / RT 逾 30d | `"expired"` | OpenIddict 驗票拒絕並定時清理 | `apps/identity-api/OAuth/OAuthServerExtensions.cs`（Token 效期設定） |
| `openiddict_tokens` | `"valid"` | `POST /connect/revocation`（RFC 7009） | 提供有效 Client 驗證與 Token | `"revoked"` | 單筆或依規範撤銷對應 Refresh Token | `apps/identity-api/OAuth/OAuthServerExtensions.cs` `SetRevocationEndpointUris` |
| `openiddict_tokens` | `"valid"` | 會員變更 / 重設密碼、到期變更密碼、無密碼會員設定密碼 | `ChangePasswordHandler` / `ResetPasswordHandler` / `ExpiredPasswordHandler` / `SetPasswordHandler` → `PasswordChanger` | `"revoked"` | 呼叫 `RevokeAllTokensAsync` 經 OpenIddict Manager 撤銷該會員全裝置 Token | `apps/identity-api/Security/PasswordChanger.cs`, `apps/identity-api/Repositories/ConnectedAppRepository.cs` |
| `openiddict_authorizations` | `[*]` | 隱式授權或 Consent 核准 | 第一方建 `AdHoc`，第三方建 `Permanent` | `"valid"` | 保存會員對特定 Client 之核准 scopes | `apps/identity-api/OAuth/AuthorizationManagerExtensions.cs` `CreateForMemberAsync`, `apps/identity-api/OAuth/Controllers/ConsentController.cs` `Post` |
| 雙表家族連動 | `"redeemed"`（重放）+ `"valid"` | 攻擊者或競態重複送出已輪替 Refresh Token | `ReuseLeeway = TimeSpan.Zero` | Authorization ＋同家族全 `valid` Token → `"revoked"` | 家族所有裝置被迫重新登入授權（原已 `redeemed` 者維持 `redeemed`） | `apps/identity-api/OAuth/OAuthServerExtensions.cs` `SetRefreshTokenReuseLeeway` |
| `openiddict_authorizations` ＋ Token | `"valid"` | 會員解除已連結應用（單一授權） | `DELETE /api/v1/member/connected-apps/{appId}` | `"revoked"` | 撤銷該授權與其下 Token | `apps/identity-api/Repositories/ConnectedAppRepository.cs` `RevokeGrantAsync` |
| `openiddict_authorizations` ＋ Token | `"valid"` | 登出所有裝置；建立員工帳號或變更員工 Email 時，作廢占用該 Email 的帳號 | 該會員全部授權 | `"revoked"` | 呼叫 `RevokeAllGrantsAsync` | `apps/identity-api/Handlers/LogoutAllDevicesHandler.cs`, `CreateEmployeeHandler.cs`, `EmployeeManagementHandler.cs` |
| `openiddict_authorizations` ＋ Token | `"valid"` | 會員停權 | `POST /api/v1/admin/members/suspensions` | `"revoked"` | `RevokeBySubjectAsync` 撤銷該會員全部授權與 Token；其 `Active` 應用另行斷路 | `apps/identity-api/Handlers/MemberSuspensionHandler.cs` |
| `openiddict_tokens` | `"valid"` | 員工帳號重設密碼／改 Email、LDAP 同步或定期比對發現異動 | 僅撤銷 Token，授權保留 | `"revoked"` | 呼叫 `RevokeAllTokensAsync` | `apps/identity-api/Handlers/EmployeeManagementHandler.cs`, `Security/LdapMirrorSync.cs`, `Workers/LdapReconciliationWorker.cs` |
| 雙表應用連動 | `"valid"` | 管理員觸發緊急斷路 `TripAsync` | 應用切換至 `Suspended` | 該應用全部 Token & Auth → `"revoked"` | 呼叫 `RevokeByApplicationIdAsync` 單交易清場 | `apps/auth-shared/ApplicationCircuitBreaker.cs` `TripAsync` |

---

## 六、一次性驗證憑證生命週期（VerificationToken & SmsOtp）

會員驗證包含三種一次性憑證實體，皆具備**「60 秒冷卻防濫發」**與**「發新碼自動作廢舊碼」**的防重放保護：
1. **註冊驗證權杖（`RegistrationToken`）**：效期 **24 小時**（受 **60 秒**同 Email 冷卻保護，記於 `registration_cooldowns`；逾效期後保留 **7 天**再清除，確保晚點連結的使用者仍能收到 `410 Gone` 引導重寄），核銷於 `POST /api/v1/auth/register/complete` 並同時設定密碼建立（或啟用）`Active` 會員。
2. **Email 權杖（`VerificationToken`）**：`EmployeeEmailVerification` 效期 **24 小時**（受 **60 秒**單人鎖定冷卻限制，驗證成功僅寫入 `EmailVerifiedAt` 不改會員狀態）、`PasswordReset` 效期 **15 分鐘**，以 `UsedAt` 與 `ExpiresAt` 判斷是否有效（過期核銷回 `410 Gone`）；升版前舊的 `EmailVerification` 一律回 `410 Gone`。
3. **簡訊驗證碼（`SmsOtp`）**：效期 **5 分鐘**、單筆最多允許驗證錯誤 **5 次**（滿 5 次即鎖死回 `400 sms-otp-max-attempts`）。

> **實作進度註記**：`SmsOtpPurpose` 雖已定義 `PhoneVerification (1)`、`Login (2)` 與 `PasswordReset (3)`，現行控制器與 Handler **僅開放 `PhoneVerification`**（手機綁定與驗證），`Login` 與 `PasswordReset` 簡訊驗證端點尚未實作。

<!-- diagram: sm-06-verification-token-sms-otp | 一次性驗證憑證（Email 權杖與簡訊 OTP）狀態機 -->
```mermaid
stateDiagram-v2
  state "Email 驗證 / 重設權杖 (VerificationToken)" as EmailToken {
    [*] --> VT_Active: 註冊(24h) / 忘記密碼(15m) · 同用途舊碼設 UsedAt
    VT_Active --> VT_Used: verify-email / reset-password / 重發取代
    VT_Active --> VT_Expired: 超過 ExpiresAt (驗證回 410 Gone)
  }

  state "密碼變更票證 (ExpiredPasswordChange · 10m)" as ChangeToken {
    [*] --> PC_Active: 密碼到期者通過登入驗證 · 舊票證作廢
    PC_Active --> PC_Used: expired-password 成功 / 新票證、改密碼、重設、登出所有裝置取代
    PC_Active --> PC_Expired: 超過 10 分鐘 (回 401)
  }

  state "簡訊驗證碼 (SmsOtp · 5m / MaxAttempts=5)" as SmsOtp {
    [*] --> OTP_Active: POST send-sms-otp (60s 冷卻 · Consume 舊碼)
    OTP_Active --> OTP_Active: verify-phone 錯誤 (Attempts++, < 5)
    OTP_Active --> OTP_Consumed: verify-phone 成功 (寫 phone_verified_at) / 重發取代
    OTP_Active --> OTP_MaxAttempts: 第 5 次錯誤 (Attempts >= 5, 回 400)
    OTP_Active --> OTP_Expired: 超過 5 分鐘 (回 400)
  }
```

### 狀態轉換表

| 憑證類型 | 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用（冷卻 / 作廢 / 欄位更新） | 程式碼位置 |
|---|---|---|---|---|---|---|
| `RegistrationToken` | `[*]` / 舊 `Active` | 申請註冊 `POST /auth/register` 或存量 `Pending` 呼叫 `POST /auth/forgot-password`（#156） | 受共用 **60 秒**冷卻限制（以不分大小寫 Email 雜湊記於 `registration_cooldowns`，冷卻中不重寄且不作廢舊權杖；`register` 回 `200`，`forgot-password` 僅卡到註冊冷卻時回 `200`、自身忘記密碼冷卻中回 `429`） | `Active`（舊碼轉 `Used`） | 先將同 Email 未使用權杖設 `UsedAt = now`，再發新碼並寫入 Outbox | `apps/identity-api/Handlers/RegisterMemberHandler.cs`, `ForgotPasswordHandler.cs` |
| `RegistrationToken` | `Active` | `POST /auth/register/complete` | 權杖匹配、未用未過期且對應 Email 非 `Active/Suspended/LDAP` | `Used` | 原子核銷 `UsedAt = now`，同交易建立（或原地啟用）`Active` 會員 | `apps/identity-api/Handlers/CompleteRegistrationHandler.cs` |
| `VerificationToken` | `[*]` / 舊 `Active` | 忘記密碼 `POST /auth/forgot-password` / 員工驗證 | `PasswordReset` 受 **60 秒**冷卻限制（記於 `password_reset_cooldowns`，不論是否已註冊；`Pending` 會員除外，不發 `PasswordReset` 改寄註冊驗證信） | `Active`（舊碼轉 `Used / Superseded`） | 先將同會員同 `Purpose` 未用權杖設 `UsedAt = now`，再發新碼並寫入 Outbox | `apps/identity-api/Handlers/ForgotPasswordHandler.cs`, `EmployeeEmailVerificationHandler.cs` |
| `VerificationToken` | `Active` | `verify-email`（僅員工）/ `POST /auth/reset-password` | 權杖匹配且未用未過期（舊 `EmailVerification` 回 `410`） | `Used` | 寫入 `UsedAt = now`；若為重設密碼同步刷新 `SecurityStamp` 與撤銷 Token | `apps/identity-api/Handlers/VerifyEmailHandler.cs`, `ResetPasswordHandler.cs` |
| `VerificationToken` | `Active` | 核銷請求發生於效期後 | `UsedAt == null && ExpiresAt < now` | `Expired` | 拒絕核銷並回傳 `410 Gone` | `apps/identity-api/Handlers/VerifyEmailHandler.cs`, `ResetPasswordHandler.cs` |
| `VerificationToken` | `[*]` → `Active` → `Used` | 密碼到期或 LDAP `pwdReset=TRUE` 的登入回 `403`；`POST /api/v1/auth/expired-password` | `ExpiredPasswordChange`：10 分鐘、單次；Security Stamp 改變、停權、密碼登入停用時無效（LDAP 帳號須附 `currentPassword`） | `Used` | 成功即改密碼並登入（#113、#125） | `apps/identity-api/Handlers/ExpiredPasswordHandler.cs` |
| `SmsOtp` | `[*]` / 舊 `Active` | `POST /api/v1/auth/send-sms-otp` | 同手機號同 `Purpose` **60 秒**冷卻保護 | `Active`（舊碼轉 `Consumed`） | 呼叫 `Consume(now)` 作廢未消耗舊碼，建立 5 分鐘效期新 OTP | `apps/identity-api/Sms/SmsOtpService.cs`, `SendSmsOtpHandler.cs` |
| `SmsOtp` | `Active` | `POST /api/v1/auth/verify-phone`（驗證碼錯誤） | 尚未過期且 `Attempts + 1 < 5` | `Active` | `Attempts++`；達第 5 次時轉為 `MaxAttemptsReached` 並回 `400 sms-otp-max-attempts` | `apps/identity-api/Entities/SmsOtp.cs`, `VerifyPhoneHandler.cs` |
| `SmsOtp` | `Active` | `POST /api/v1/auth/verify-phone`（驗證碼正確） | 未過期且 `Attempts < 5` | `Consumed` | 呼叫 `Consume(now)`；若會員已登入則更新 `phone_number` 與 `phone_verified_at` | `apps/identity-api/Handlers/VerifyPhoneHandler.cs` |
| `SmsOtp` | `Active` | 核銷發生於 `now > ExpiresAt` | 超過 5 分鐘 | `Expired` | 拒絕驗證並回傳 `400 sms-otp-expired` | `apps/identity-api/Entities/SmsOtp.cs` |

---

## 七、Transactional Outbox 寄信任務生命週期（OutboxMessage）

為避免「註冊成功寫入 DB 但寄信失敗」或「寄出信件卻 DB 回滾」的雙寫不一致問題（ADR 0003），`identity-api` 將所有驗證信與密碼重設信、`admin-api` 將審核核准／退件通知信（`apps/admin-api/Services/ApplicationStatusService.cs`），與業務異動包裝於**同一資料庫交易**寫入 `outbox_messages`，交由 `identity-api` 的背景 `EmailDispatchWorker` 每 **5 秒**輪詢非同步派發：
- `from_name` 為寄件者名稱，NULL 時用系統預設（`Smtp:FromName`）；審核結果信固定寫 `Auth Platform 審查中心`。
- 每次寄信**前**先寫入 `LastAttemptAt` 並將 `AttemptCount++` 存檔，存檔失敗就不寄、不計次；寄出後寫回持續失敗時，重寄仍受退避與上限限制（最多 `MaxRetries` 次）。
- 派發失敗時不會永久丟失，而是將 `RetryCount++`、記錄 `ErrorMessage`，並套用指數退避 `min(2^max(RetryCount, AttemptCount), 3600)` 秒後重試。
- 當 `RetryCount` 或 `AttemptCount` 任一達到上限 `MaxRetries` 時進入 `Exhausted` 終態，Worker 查詢條件不再撈取該筆任務。
- `MaxRetries` 依信件類別在寫入時決定：通知類 35 次（合計約 24 小時），時效類（含驗證碼或一次性連結）5 次（預設值）。上線前已寫入的列沿用原上限。
- Worker 依 `MaxRetries`、`CreatedAt` 由小到大寄送，時效類先寄。
- 管理員可在管理後台「寄送失敗」查詢有失敗紀錄（`RetryCount > 0`）或次數已用盡的信件（`GET /api/v1/admin/failed-emails`），沒有重寄功能；寄出後寫回失敗者，次數用盡前不列出。
- 正常停機取消寄送時退回 `AttemptCount`（保留 `LastAttemptAt`），不消耗寄送額度；程序被強制終止時照樣計次。
- 以 SQL 人工重寄時，`retry_count` 與 `attempt_count` 要一起歸零。

<!-- diagram: sm-07-outbox-email-dispatch | Transactional Outbox 寄信任務狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> Pending: 註冊 / 忘記密碼 / 審核結果同 DB 交易寫入 (RetryCount=0, AttemptCount=0)
  Pending --> Processed: EmailDispatchWorker (5s 輪詢) 寄信成功
  Pending --> Retrying: 寄信失敗，或寄出後寫回失敗 (AttemptCount=1)
  Retrying --> Retrying: 再失敗且次數 < MaxRetries (指數退避 2^n 秒，上限 1 小時)
  Retrying --> Processed: 重試寄信成功 (寫 ProcessedAt, 清空 ErrorMessage)
  Retrying --> Exhausted: RetryCount 或 AttemptCount 達 MaxRetries (停止撈取)
```

### 狀態轉換表

| 起點狀態 | 觸發事件 / 背景輪詢 | 前置條件 / 退避公式 | 目標狀態 | 副作用（欄位更新） | 程式碼位置 |
|---|---|---|---|---|---|
| `[*]` | 申請註冊 / 忘記密碼 Handler Commit、審核核准／退件 Commit | 與權杖建立或審核狀態異動同一 DB 交易 | `Pending` | `ProcessedAt=null`, `RetryCount=0`, `AttemptCount=0`, `MaxRetries` 通知類 35、時效類 5 | `apps/identity-api/Entities/OutboxMessage.cs`, `RegisterMemberHandler.cs`, `apps/admin-api/Services/ApplicationStatusService.cs` |
| `Pending` / `Retrying` | 寄信前存檔 | 滿足退避時間 | （狀態不變） | 寫入 `LastAttemptAt = now`、`AttemptCount++` | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Pending` / `Retrying` | `EmailDispatchWorker` 寄信成功 | SMTP 成功且寫回成功 | `Processed` | 寫入 `ProcessedAt = now`，清空 `ErrorMessage` | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Pending` / `Retrying` | 寄信拋出例外 | `RetryCount + 1 < MaxRetries` 且 `AttemptCount < MaxRetries` | `Retrying / Backoff` | `RetryCount++`, 寫入 `ErrorMessage` | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Pending` / `Retrying` | 寄出後寫回失敗 | `AttemptCount < MaxRetries` | `Retrying / Backoff`（會重寄） | 僅保留寄信前存的 `LastAttemptAt` 與 `AttemptCount`；該輪其餘信件延到下一輪 | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Retrying / Backoff` | 下一次輪詢 | `now >= LastAttemptAt + min(2^max(RetryCount, AttemptCount), 3600) 秒` | （再次寄送） | 同「寄信前存檔」 | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Pending` / `Retrying` | 寄送中正常停機 | 停機取消 | （狀態不變） | `AttemptCount--`，保留 `LastAttemptAt` | `apps/identity-api/Workers/EmailDispatchWorker.cs` |
| `Retrying / Backoff` | 第 `MaxRetries` 次嘗試未成功寫回 | `RetryCount >= MaxRetries` 或 `AttemptCount >= MaxRetries` | `Exhausted` | Worker 篩選條件不再撈取，留存於表供維運排查 | `apps/identity-api/Workers/EmailDispatchWorker.cs` |

---

## 八、Consent Ticket 與已連結應用授權生命週期（ConsentTicket & Authorization）

授權確認與事後撤銷分屬兩個階段與生命週期：
1. **授權同意票證（`ConsentTicket`）**：在 OAuth `/connect/authorize` 需要 Explicit Consent 時產生，透過 ASP.NET Core Data Protection 加密且帶有 **5 分鐘**效期。`GET` 檢視頁面僅唯讀不消費；`POST` 提交決策時透過記憶體 `ConcurrentDictionary _consumed` 執行 `TryConsume` 原子單次消費，防止重放雙重核准。
2. **已連結應用授權**：即 `openiddict_authorizations` 中的 `Permanent` 授權（`valid` / `revoked`）。會員可於會員中心呼叫 `DELETE /api/v1/member/connected-apps/{appId}` 撤銷，該授權與其下所有 Token 一併失效。

<!-- diagram: sm-08-consent-ticket-member-grant | Consent Ticket 與已連結應用授權狀態機 -->
```mermaid
stateDiagram-v2
  state "授權同意票證 (ConsentTicket · 5m / 單次消費)" as Consent {
    [*] --> Issued: /connect/authorize 需要 Explicit Consent 時簽發
    Issued --> Issued: GET /api/v1/oauth/consent/{consentId} (唯讀不消費)
    Issued --> Approved: POST decision=approve (TryConsume + 建 Permanent Auth)
    Issued --> Denied: POST decision=deny (TryConsume + redirect access_denied)
    Issued --> TicketExpired: 超過 5 分鐘 (Read 回傳 null, HTTP 400)
  }

  state "已連結應用授權 (OpenIddict Authorization · Permanent)" as Grant {
    [*] --> GrantValid: Consent 核准建立 (status=valid)
    GrantValid --> GrantValid: DELETE /api/v1/member/connected-apps/{appId}/fields/{field} (收回選填欄位立即生效)
    GrantValid --> GrantRevoked: DELETE /api/v1/member/connected-apps/{appId} (撤銷授權與其 Token)
  }
```

### 狀態轉換表

| 所屬模型 | 起點狀態 | 觸發事件 / API 端點 | 前置條件 / 權限限制 | 目標狀態 | 副作用 / 實作邊界 | 程式碼位置 |
|---|---|---|---|---|---|---|
| `ConsentTicket` | `[*]` | `GET/POST /connect/authorize` | Explicit Client 且無既有涵蓋授權 | `Issued` | Brotli 壓縮後以 Data Protection（`v2`）加密 `consent_id`，內含 5 分鐘過期時間戳與核准欄位快照 | `apps/identity-api/OAuth/ConsentTicketService.cs` `Issue`, `AuthorizationController.cs` |
| `ConsentTicket` | `Issued` | `GET /api/v1/oauth/consent/{consentId}` | 票證未過期且未消費（否則 400） | `Issued` | 唯讀回傳即時查詢的應用名稱、票證快照的申請欄位（必要/選填/目的/尚未填寫）與請求 Scopes，**不消費**票證 | `apps/identity-api/OAuth/Controllers/ConsentController.cs` `Get` |
| `ConsentTicket` | `Issued` | `POST /api/v1/oauth/consent/{consentId}`（`approve`） | `TryConsume` 首次成功且必要欄位未取消（重送回 400） | `Consumed (Approved)` | 僅依票證快照建立或更新 `Permanent` Authorization 與已同意欄位並導回 `/connect/authorize`（有需重問變更則再次詢問，否則簽發 Code） | `apps/identity-api/OAuth/Controllers/ConsentController.cs` `Post` |
| `ConsentTicket` | `Issued` | `POST /api/v1/oauth/consent/{consentId}`（`deny`） | `TryConsume` 首次成功 | `Consumed (Denied)` | 導回 `redirect_uri?error=access_denied`（原有效授權與已同意欄位不受影響） | `apps/identity-api/OAuth/Controllers/ConsentController.cs` `Post` |
| `ConsentTicket` | `Issued` | 超過 5 分鐘效期 | `Read` 驗證時間戳失敗 | `Expired` | `ConsentTicketService.Read` 回傳 `null`（400） | `apps/identity-api/OAuth/ConsentTicketService.cs` `Read` |
| 已連結授權 | `[*]` | Consent 核准（`POST ... approve`） | — | `valid` | 建立 `Permanent` Authorization 與逐欄同意紀錄 | `apps/identity-api/OAuth/Controllers/ConsentController.cs` `Post` |
| 已連結授權 | `valid` | `DELETE /api/v1/member/connected-apps/{appId}/fields/{field}` | 限第一方 Cookie 本人且為選填欄位（必要欄位回 `400`） | `valid`（移除該欄位） | 立即從已同意欄位移除；現有 Token 呼叫 UserInfo / Profile 與換票／續約取得 ID Token 立即不再回傳 | `apps/identity-api/Repositories/ConnectedAppRepository.cs` |
| 已連結授權 | `valid` | `DELETE /api/v1/member/connected-apps/{appId}` | 限第一方 Cookie 會員本人（查無、非本人、已撤銷回 `404`） | `revoked` | 撤銷該授權下所有 Token 與授權本體 | `apps/identity-api/Repositories/ConnectedAppRepository.cs` `RevokeGrantAsync` |

---

## 九、登入會話生命週期（Session）

> 依據 ADR 0012、ADR 0018 與 `docs/specs/member-security-and-devices-spec.md`。

<!-- diagram: sm-09-session-lifecycle | 登入會話 Session 狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> Active: 登入成功（含第二因子）建立 Session
  Active --> Active: 有活動或換票，節流更新 LastSeenAt
  Active --> Revoked: 單機登出 / 切換帳號 / 登出所有裝置 / 改密碼 / 重設密碼 / 停權、角色異動等帳號管理
  Active --> Expired: 閒置 14 天或滿 30 天
```

### 狀態轉換表

| 起點狀態 | 觸發事件 | 前置條件 | 目標狀態 | 副作用 |
|---|---|---|---|---|
| `[*]` | 登入成功；第一方 App 換 token | 已通過密碼與（若啟用）第二因子；密碼到期者須先改密碼（社群登入除外，Session 記錄 `auth_method`） | `Active` | 寫入 Session 與 LoginAttempt；網頁 Cookie 帶 SessionId；第一方與第三方 Token 帶 `sid` |
| `Active` | 任何已驗證請求、Refresh Token 換票 | 距上次更新超過節流間隔 | `Active` | 更新 `LastSeenAt` 並延長滑動期限（不超過絕對上限） |
| `Active` | 單機登出 | 會員本人於第一方 Cookie 操作 | `Revoked` | 寫入撤銷時間；該 Session 下一次請求立即被拒 |
| `Active` | 同一瀏覽器登入另一個帳號 | 新登入完全成功，且請求帶著另一位會員的有效 Session Cookie | `Revoked` | 撤銷舊 Session，其授權的第一方與第三方 Token 一併失效 |
| `Active` | 登出所有裝置 | 重新輸入密碼；保留目前這台 | `Revoked` | 撤銷其他 Session、撤銷該會員全部 OAuth 授權與 Token、清除信任裝置 |
| `Active` | 改密碼、無密碼會員設定密碼 | 保留目前這台 | `Revoked` | 輪替 Security Stamp，撤銷其他 Session |
| `Active` | 重設密碼、到期變更密碼 | — | `Revoked` | 輪替 Security Stamp，撤銷全部 Session（含目前這台與行動端；到期變更密碼成功後另建新 Session） |
| `Active` | 停權、角色異動、首次啟動升級既有會員、員工帳號管理（重設密碼、改 Email；建立或改 Email 時作廢占用該 Email 的帳號）、LDAP 同步或定期比對發現異動 | — | `Revoked` | 撤銷全部 Session |
| `Active` | 閒置 14 天或距建立滿 30 天 | — | `Expired` | 請求被拒，需重新登入；紀錄保留供裝置清單與稽核 |

---

## 十、二階段驗證登入挑戰（Two-Factor Challenge）

> 依據 ADR 0012；失敗處理依 ADR 0015。

<!-- diagram: sm-10-two-factor-challenge | 二階段驗證登入挑戰狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> ChallengePending: 密碼或社群登入通過，發待驗證票證
  ChallengePending --> ChallengePending: 錯誤，計入退避與累計
  ChallengePending --> SessionIssued: 第二因子正確
  ChallengePending --> Voided: 密碼登入停用、第二步暫停、換發新票證、2FA 全部解除、停權或員工帳號管理
  ChallengePending --> Expired: 票證逾時
```

### 狀態轉換表

| 起點狀態 | 觸發事件 | 前置條件 | 目標狀態 | 副作用 |
|---|---|---|---|---|
| `[*]` | 密碼或社群登入通過 | 會員已啟用 2FA 且該裝置不在信任名單 | `Challenge Pending` | 發短效、單次、綁定會員與回跳目標的票證；不建立 Session |
| `Challenge Pending` | 第二因子錯誤 | 未達停用門檻 | `Challenge Pending` | 計入帳號＋IP 退避與帳號累計（不因重登歸零） |
| `Challenge Pending` | 第二因子正確（TOTP、Email 驗證碼或復原碼） | 驗證碼未過期、未重複使用 | `Session Issued` | 建立 Session；若勾選信任裝置則寫入伺服器端記錄；復原碼用過即作廢 |
| `Challenge Pending` | 密碼登入停用 | 跨 IP 累計達門檻 | `Voided` | 票證作廢，見第一組狀態機 |
| `Challenge Pending` | 第二步暫停 | 停用期間第二步失敗滿 10 次 | `Voided` | 全部票證作廢，直到重設密碼 |
| `Challenge Pending` | 同一會員再次通過第一步（密碼或社群登入） | 該次登入需要第二因子（非信任裝置），因而發出新票證 | `Voided` | 舊票證作廢，只留新的一張 |
| `Challenge Pending` | 解除最後一種第二因子；停權；員工帳號重設密碼、改 Email；建立員工或改 Email 時作廢占用該 Email 的帳號 | — | `Voided` | 票證作廢 |
| `Challenge Pending` | 票證逾時 | — | `Expired` | 須重新輸入密碼取得新票證 |

---

## 十一、社群身分與補填票證（External Identity & Social Signup Ticket）

> 依據 ADR 0014。外部身分以（提供者, `sub`）為準；解除採軟刪除。

```mermaid
stateDiagram-v2
  [*] --> Linked: 登入自動綁定、新會員建立、或已登入會員綁定
  Linked --> Unlinked: 會員輸入目前密碼解除
  Unlinked --> Linked: 已登入會員重新綁定或轉移
  Unlinked --> Unlinked: 社群登入 → link-required，不綁回
```

```mermaid
stateDiagram-v2
  [*] --> Issued: 拿不到可用 Email，發 15 分鐘票證與瀏覽器 Cookie
  Issued --> CodeSent: 補填 Email（未註冊寄驗證碼；已註冊寄通知信，不設驗證碼）
  CodeSent --> CodeSent: 驗證碼錯誤，未滿 5 次
  CodeSent --> Used: 驗證碼正確，建立會員並登入
  CodeSent --> Expired: 錯 5 次作廢，或票證逾時
  Issued --> Expired: 票證逾時
```

### 狀態轉換表

| 起點狀態 | 觸發事件 | 前置條件 | 目標狀態 | 副作用 |
|---|---|---|---|---|
| `[*]` | 社群登入成功且需綁定 | 無此（提供者, sub）紀錄，且符合自動綁定規則或為新會員 | `Linked` | 新增 `external_identities`；新會員為無密碼會員 |
| `Linked` | 會員解除綁定 | 輸入目前密碼正確（無密碼回 400） | `Unlinked` | 寫入 `unlinked_at`；該社群帳號立即不能登入 |
| `Unlinked` | 社群登入 | — | `Unlinked` | 回 `link-required`，不建立會員、不自動綁定 |
| `Unlinked` | 已登入會員綁定同一社群帳號 | 登入會員與發起者相同 | `Linked` | 重新啟用或轉移擁有者 |
| `Issued` | 補填 Email | 瀏覽器帶綁定 Cookie；Email 格式合法且社群帳號未綁定（不論 Email 是否已被使用） | `CodeSent` | 未註冊寄 6 碼驗證碼；已註冊寄「您已有帳號」通知信（`Pending` 寄註冊驗證信），不設驗證碼（同樣寫入冷卻與收件人；補填的目標 Email 冷卻記於 `registration_cooldowns`，key 與註冊分開） |
| `CodeSent` | 驗證碼正確 | 未過期、未用過 | `Used` | 建立會員（Email 已驗證）、發 Session |
| `CodeSent` | 驗證碼連錯 5 次 | — | `Expired` | 票證作廢 |

---

## 十二、平台角色（管理員與超級管理員）

> 規格見 `docs/specs/admin-management.md`（#111）與 `docs/specs/openldap-integration.md` §6（#123）。`employee` 是 LDAP 員工帳號的角色（#125）。

<!-- diagram: sm-11-platform-role | 平台角色狀態機 -->
```mermaid
stateDiagram-v2
  [*] --> member: 註冊
  [*] --> employee: 超級管理員建立員工帳號
  member --> admin: 超級管理員指派（admin.grant）
  employee --> admin: 超級管理員指派（admin.grant）
  admin --> member: 超級管理員撤銷（admin.revoke）
  admin --> employee: 撤銷 LDAP 帳號（admin.revoke）
  admin --> super_admin: 超級管理員升級（super_admin.grant）／升版（super_admin.migrate）
  super_admin --> admin: 另一位超級管理員降級（super_admin.revoke）
  member --> super_admin: 首次啟動（admin.bootstrap）
```

### 狀態轉換表

| 起點狀態 | 觸發事件 | 前置條件 / 錯誤碼 | 目標狀態 | 副作用 |
|---|---|---|---|---|
| `[*]` | `POST /api/v1/admin/employees` | 見第一節 | `employee` | 建立 LDAP 員工帳號 |
| `member`／`employee` | `POST /api/v1/admin/administrators` | 操作者重新輸入密碼；對象為 `Active`（否則 `409 member-not-active`） | `admin` | 刷新 `SecurityStamp`、撤銷全部 Session、寫稽核 `admin.grant`、寄通知信 |
| `admin` | `POST /api/v1/admin/administrators/revocations` | 不能撤銷自己（`409 cannot-revoke-self`）；超級管理員須先降級（`409 super-administrator-must-be-demoted`） | `member`（LDAP 帳號回到 `employee`） | 同上，稽核為 `admin.revoke` |
| `admin` | `POST /api/v1/admin/administrators/super-admins` | 對象為啟用中的 `admin`（`409 not-administrator`／`member-not-active`） | `super_admin` | 同上，稽核為 `super_admin.grant` |
| `super_admin` | `POST /api/v1/admin/administrators/super-admins/revocations` | 不能降級自己（`409 cannot-demote-self`） | `admin` | 同上，稽核為 `super_admin.revoke` |
| `member`／`admin` | `POST /api/v1/setup/admin` | 沒有任何超級管理員且啟動權杖正確 | `super_admin` | 見第一節（`admin.bootstrap`） |
| `admin` | identity-api 升版 migration | 既有全部 `admin`（含停權中） | `super_admin` | 寫一筆稽核 `super_admin.migrate` |

以上端點僅限啟用中且已啟用二階段驗證的 `super_admin`。
