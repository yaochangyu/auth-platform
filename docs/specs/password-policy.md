# 功能規格書：密碼政策與密碼稽核紀錄（#113）

狀態：**定案**（審查後；決策見文末）。

## Problem Statement

密碼可無限期沿用、可改回用過的舊密碼；帳號被猜測或密碼被異動時，管理方沒有長期可查的軌跡。

## Solution

禁用目前及前 3 次密碼、每 180 天須變更，並把登入失敗與密碼異動寫入管理後台的稽核紀錄永久保存。

## User Stories

1. 身為會員，改密碼或重設密碼時不能沿用目前或最近 3 次用過的密碼。
2. 身為會員，密碼到期前 14 天起登入後會看到提示，可以略過。
3. 身為會員，密碼到期後仍能當場改密碼完成登入，不必先收信。
4. 身為只用社群登入的會員，不受到期限制。
5. 身為管理員，能在稽核紀錄查到某會員的登入失敗與密碼異動。

## 規則

### 複雜度

8～128 字，含大寫、小寫、數字、特殊符號。特殊符號僅認 32 個可見 ASCII 標點（U+0021–002F、003A–0040、005B–0060、007B–007E，#121）；空白、中文、全形等仍可使用但不計入。只影響之後設定的密碼，既有密碼照常登入。

### 禁用舊密碼

- 新密碼不得與**目前**及**前 3 次**密碼相同（共最多比對 4 組雜湊）。
- 歷史自上線後累積；只存雜湊，每位會員最多保留 3 筆，超過刪最舊。
- 適用：變更密碼、重設密碼、到期強制變更。首次設定密碼沒有歷史可比。
- 並行的密碼異動以會員列鎖序列化；重設權杖與變更票證以條件式更新確保只用一次。
- 違反回 `400` `…/errors/password-reused`。
- 檢查順序：輸入格式與強度 → 身分（目前密碼／重設權杖／變更票證）→ 舊密碼比對。身分未通過前不得回 `password-reused`。
- 被拒時不消耗重設權杖或變更票證，也不做任何撤銷。
- 新會員於驗證 Email 後設定密碼直接成為 `Active`；存量待驗證會員重新申請註冊時，於完成註冊前不變更原資料，完成時覆寫密碼。註冊與建立第一位管理員不比對、不寫歷史。

### 有效期限

- 有密碼的會員每 180 天須變更。沒有密碼（只用社群登入）者不適用。
- 起算點：`members.password_changed_at`；有密碼但此欄為空（例如滾動部署時舊版寫入的會員）以 `created_at` 起算。空字串雜湊視為沒有密碼。註冊、建立第一位管理員（新會員）、改密碼、重設、首次設定密碼都重新起算。
- 既有有密碼的帳號：上線的資料庫 migration 寫入當下時間（即上線日起算）。
- 到期時間 `expiresAt = password_changed_at + 180 天`。`now >= expiresAt` 為**已到期**；`expiresAt - 14 天 <= now < expiresAt` 為**即將到期**。

### 即將到期：提示

- 登入成功回應（`login`、`login/two-factor`）帶 `passwordExpiresAt`，只在即將到期時非 null。
- 新端點 `GET /api/v1/member/password/status`（僅第一方 Cookie）供社群登入後與頁面重整時查詢。不放進 `member/profile`，避免第三方 Bearer Token 讀到。
- member-web 登入後顯示提示：「立即變更」或「稍後再說」；略過後續走原本的 `returnUrl`。每次登入提示一次。

### 到期後：密碼登入

- 判斷順序：停用 → 退避 → 密碼 →（Pending 轉回 `401 invalid-credentials` 並計入退避／停權回 `403`）→ 第二因子（含信任裝置）→ **到期**。
- 密碼與第二因子都通過才回到期錯誤，避免只知道密碼的人繞過 2FA 改掉密碼。
- 回應 `403` `…/errors/password-expired`，不建立 Session，另帶 `changeToken`（10 分鐘、單次成功使用、只存雜湊）與 `returnUrl`。
- `POST /api/v1/auth/expired-password`（`changeToken`、`newPassword`、`confirmPassword`）：改密碼並直接登入，回應同登入成功。套用登入的 IP 限流。
- 票證在下列情況失效（回 `401` `…/errors/password-change-token-invalid`）：逾時、已使用、被新票證取代、會員 Security Stamp 已變（重設、改密碼、管理員異動）、登出所有裝置（不輪替戳記，明確作廢票證）、會員非 Active、密碼登入已停用。
- 變更成功的副作用與改密碼相同：輪替 Security Stamp、撤銷全部舊 Session、清信任裝置與待確認的 Email 變更、撤銷已授權應用程式的 Token（到期本身不撤銷）。
- 到期被擋記入登入紀錄與稽核，原因 `password-expired`；失敗計數照「密碼正確」處理（歸零規則沿用現行）。
- 此時勾選「信任此裝置」不建立信任紀錄（反正變更密碼會全部清除）。
- 忘記密碼／重設密碼照常可用。

### Session 的登入方式

`sessions.auth_method` 只有兩類，空值（上線前建立者）視為密碼系：

| 建立 Session 的位置 | 類別 |
|---|---|
| 密碼登入（含信任裝置） | `password` |
| 密碼登入後的第二步 | `password` |
| 到期密碼變更 | `password` |
| 社群登入回呼、社群補填 Email 完成 | `social` |
| 社群登入後的第二步（票證帶 `via_social`） | `social` |

### 到期後：OAuth 授權

僅限密碼系 Session 且會員密碼已到期；社群登入的 Session 不受影響。

- `GET /connect/authorize`（含已有永久授權的第三方）：不發授權碼，302 到 member-web `/password-expired?returnUrl=<原授權網址>`。`prompt=none` 導回 `redirect_uri?error=interaction_required`，帶原 `state` 與 `error_uri=…/errors/password-expired`。
- `GET /api/v1/oauth/consent/{consentId}`：`403 …/errors/password-expired`，附 `returnUrl`（原授權網址）。
- `POST` 同意（瀏覽器原生表單）：核准改 302 到強制變更頁；拒絕照常導回 Client。
- 不受影響：第三方已取得的 Token 與換票、Client Credentials、已發出的授權碼。第一方 Token 綁定 Session，最長 30 天自然失效。
- 導向網址由設定鍵 `Auth:MemberPasswordExpiredUrl` 決定。

### 到期後：既有的網頁 Session

- member-web 依 `password/status` 的 `changeRequired` 導向強制變更頁。
- identity-api 另擋敏感操作（回 `403 …/errors/password-expired`），避免直接呼叫 API 繞過到期：變更 Email、變更手機、二階段驗證的設定／啟用／寄碼／解除／復原碼、社群解除綁定；發起社群綁定是瀏覽器導覽，改 302 到強制變更頁。
- 照常可用：改密碼、登出、撤銷 Session 與已授權應用程式、各項查詢。管理員指派端點（第一方 Token）不受此限。

### 行動端

第一方 App 依 ADR-0008 以系統瀏覽器走授權碼流程，使用者會在瀏覽器看到強制變更頁。`prompt=none` 收到 `interaction_required` + `error_uri`；直接呼叫 JSON 登入 API 者收到 `403 password-expired`。

## 稽核紀錄

寫入既有的 `audit_logs`（admin-api 建立、不可改刪），`targetType = member`，`targetId`、`actorMemberId` 皆為該會員。決策見 ADR-0016。

| action | 時機 | details |
|---|---|---|
| `member.login_failed` | 既有帳號的密碼、第二因子、重新輸入密碼失敗，以及被停權／未啟用／到期擋下 | `{ "reason", "method" }` |
| `member.password_change` | 改密碼、到期強制變更 | `{ "trigger": "voluntary" \| "expired" }` |
| `member.password_reset` | 忘記密碼重設 | `{}` |
| `member.password_set` | 無密碼會員首次設定密碼 | `{}` |

- `reason`：`invalid-password`、`invalid-second-factor`、`member-not-active`、`member-suspended`、`password-expired`。退避等待中（`backoff`）與密碼登入停用後（`password-disabled`）的請求沒有比對任何憑據、數量由呼叫端控制，**不寫稽核**，只進 90 天的登入紀錄。
- `method`：沿用登入紀錄（`password`、`two-factor`、`reentry`、社群提供者）。敏感操作的第二因子錯誤目前不寫登入紀錄，稽核仍要寫，`method = reentry`。
- 內容只有時間、會員 Id、事件、原因、來源 IP；不含 Email、密碼、雜湊、驗證碼、權杖。取不到 IP 記 `unknown`。
- 不存在的帳號不寫。
- `actorMemberId` 在登入失敗時是**被嘗試的帳號**，實際操作者可能是他人；admin-web 的說明需註明。
- 順序：密碼、歷史、Session 撤銷、稽核、第三方 Token 撤銷都在**同一個資料庫交易**提交。
- 稽核寫不進去（表不存在或拒絕新增）時回 `503` `…/errors/audit-not-ready`，密碼、歷史、權杖、第三方 Token 都不變。登入失敗的稽核寫入失敗只記錯誤日誌，不改變登入回應。
- 查詢沿用 `GET /api/v1/admin/audit-logs`（`action`、`targetId` 篩選）；admin-web 的動作下拉加上這 4 項。

## Implementation Decisions

- 資料：`members.password_changed_at`（nullable，無密碼者為 null）、`password_histories`（member_id、password_hash、created_at）、`sessions.auth_method`、`VerificationTokenPurpose.ExpiredPasswordChange`（Payload 帶 Security Stamp 與 returnUrl）。
- 領域：`PasswordPolicy` 純函式（到期、提示期、保留筆數）；時間一律 `TimeProvider`。
- 舊密碼比對用 `IPasswordHasher.VerifyHashedPassword`（每組雜湊鹽值不同，不能直接比字串）。
- 登入紀錄失敗原因新增 `password-expired`。
- 部署順序：先完成 admin-api 的 migration，identity-api 的改密碼與忘記密碼才能使用。
- 前端（member-web）：到期強制頁 `/password-expired`、登入後提示、各改密碼表單顯示 `password-reused`。

## Testing Decisions

BDD＋WebApplicationFactory＋Testcontainers，時間以假時鐘推進或直接回填 `password_changed_at`。前端以瀏覽器驗證。

- `tests/IdentityApi.Tests/Features/PasswordHistory.feature`
- `tests/IdentityApi.Tests/Features/PasswordExpiry.feature`
- `tests/IdentityApi.Tests/Features/PasswordAudit.feature`
- `tests/IdentityApi.Tests/Features/OAuth/PasswordExpiryAuthorize.feature`

## 上線前必要條件

- 隱私聲明（站外頁面）完成更新：稽核紀錄永久保存含來源 IP。
- admin-api 的資料庫 migration 已套用。

## Out of Scope

可調整的政策參數、管理員強制某人改密碼、到期 Email 通知、稽核查詢介面的會員搜尋、隱私聲明頁面。

## 已知風險

- 既有帳號同一天起算，上線第 166～180 天會集中出現提示與強制變更。
- 稽核永久保存含 IP（個資），筆數隨惡意嘗試增加；只有 IP 限流與退避限制其速度。
- `audit_logs` 由 admin-api 建立：沒部署 admin-api 的環境無法改密碼。

## 定案決策

| 代號 | 決定 |
|---|---|
| D1 | 社群登入建立的 Session 不受到期限制 |
| D2 | 網頁由畫面導向改密碼，API 另擋敏感操作 |
| D3 | 退避中的請求不寫稽核 |
| N1 | 密碼登入停用後的請求不寫稽核，只進 90 天登入紀錄 |
| D4 | 稽核表無法寫入時密碼異動回 503 |
| D5 | 到期本身不動第三方 Token，改完密碼即撤銷 |
| D6 | 行動端訊號為 `interaction_required` + `error_uri` |
| D7 | 註冊設定的密碼不寫稽核 |
| D8 | 隱私聲明站外更新，列為上線前必要條件 |
