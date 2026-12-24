# 功能規格書：密碼政策與密碼稽核紀錄（#113）

狀態：**草案，待審查**。標示「⚑D<n>」者為待決事項，內文先依建議選項撰寫（見文末）。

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

維持現行：8～128 字，含大寫、小寫、數字、特殊符號。

### 禁用舊密碼

- 新密碼不得與**目前**及**前 3 次**密碼相同（共最多比對 4 組雜湊）。
- 歷史自上線後累積；只存雜湊，每位會員最多保留 3 筆，超過刪最舊。
- 適用：變更密碼、重設密碼、到期強制變更。首次設定密碼沒有歷史可比。
- 違反回 `400` `…/errors/password-reused`。
- 檢查順序：輸入格式與強度 → 身分（目前密碼／重設權杖／變更票證）→ 舊密碼比對。身分未通過前不得回 `password-reused`。
- 被拒時不消耗重設權杖或變更票證，也不做任何撤銷。
- 註冊（含待驗證會員重複註冊覆寫密碼）與建立第一位管理員不比對、不寫歷史：前者是未驗證身分的請求，比對會洩漏舊密碼。

### 有效期限

- 有密碼的會員每 180 天須變更。沒有密碼（只用社群登入）者不適用。
- 起算點：`members.password_changed_at`。註冊、建立第一位管理員（新會員）、改密碼、重設、首次設定密碼都重新起算。
- 既有有密碼的帳號：上線的資料庫 migration 寫入當下時間（即上線日起算）。
- 到期時間 `expiresAt = password_changed_at + 180 天`。`now >= expiresAt` 為**已到期**；`expiresAt - 14 天 <= now < expiresAt` 為**即將到期**。

### 即將到期：提示

- 登入成功回應（`login`、`login/two-factor`）帶 `passwordExpiresAt`，只在即將到期時非 null。
- 新端點 `GET /api/v1/member/password/status`（僅第一方 Cookie）供社群登入後與頁面重整時查詢。不放進 `member/profile`，避免第三方 Bearer Token 讀到。
- member-web 登入後顯示提示：「立即變更」或「稍後再說」；略過後續走原本的 `returnUrl`。每次登入提示一次。

### 到期後：密碼登入

- 判斷順序：停用 → 退避 → 密碼 →（Pending／停權）→ 第二因子（含信任裝置）→ **到期**。
- 密碼與第二因子都通過才回到期錯誤，避免只知道密碼的人繞過 2FA 改掉密碼。
- 回應 `403` `…/errors/password-expired`，不建立 Session，另帶 `changeToken`（10 分鐘、單次成功使用、只存雜湊）與 `returnUrl`。
- `POST /api/v1/auth/expired-password`（`changeToken`、`newPassword`、`confirmPassword`）：改密碼並直接登入，回應同登入成功。套用登入的 IP 限流。
- 票證在下列情況失效（回 `401` `…/errors/password-change-token-invalid`）：逾時、已使用、被新票證取代、會員 Security Stamp 已變（重設、改密碼、登出所有裝置、管理員異動）、會員非 Active、密碼登入已停用。
- 變更成功的副作用與改密碼相同：輪替 Security Stamp、撤銷全部舊 Session、清信任裝置與待確認的 Email 變更、撤銷已授權應用程式的 Token（⚑D5）。
- 到期被擋記入登入紀錄與稽核，原因 `password-expired`；失敗計數照「密碼正確」處理（歸零規則沿用現行）。
- 此時勾選「信任此裝置」不建立信任紀錄（反正變更密碼會全部清除）。
- 忘記密碼／重設密碼照常可用。

### 到期後：OAuth 授權

- `GET /connect/authorize`：以**密碼登入建立**的 Session 且會員密碼已到期 → 不發授權碼；302 到 member-web `/password-expired?returnUrl=<原授權網址>`。`prompt=none` 則導回 `redirect_uri?error=interaction_required`，`error_uri` 為 `…/errors/password-expired`（⚑D6）。
- `GET`／`POST /api/v1/oauth/consent/{consentId}`：同條件回 `403` `…/errors/password-expired`，不建立授權。
- **社群登入建立的 Session 不受影響**（含社群登入後通過第二因子者）（⚑D1）。因此 Session 需記錄登入方式；社群登入發的 2FA 票證也要帶著來源，第二步才不會誤擋。
- 不受影響：第三方與第一方已取得的 Access／Refresh Token、換票、Client Credentials、已發出的授權碼。

### 到期後：既有的網頁 Session

member-web 依 `password/status` 導向強制變更頁，只能改密碼或登出（⚑D2）。其他站台經 `/connect/authorize` 導過來。改密碼（`PUT /api/v1/member/password`）照常可用。

### 行動端

第一方 App 依 ADR-0008 以系統瀏覽器走授權碼流程，使用者會在瀏覽器看到強制變更頁。App 收得到的「須變更密碼」訊號為 `prompt=none` 的 `interaction_required` + `error_uri`；直接呼叫 JSON 登入 API 者收到 `403 password-expired`。既有 Token 不受影響（⚑D6）。

## 稽核紀錄

寫入既有的 `audit_logs`（admin-api 建立、不可改刪），`targetType = member`，`targetId`、`actorMemberId` 皆為該會員。決策見 ADR-0016。

| action | 時機 | details |
|---|---|---|
| `member.login_failed` | 既有帳號的密碼、第二因子、重新輸入密碼失敗，以及被停用／停權／未啟用／到期擋下 | `{ "reason", "method" }` |
| `member.password_change` | 改密碼、到期強制變更 | `{ "trigger": "voluntary" \| "expired" }` |
| `member.password_reset` | 忘記密碼重設 | `{}` |
| `member.password_set` | 無密碼會員首次設定密碼 | `{}` |

- `reason`：`invalid-password`、`invalid-second-factor`、`password-disabled`、`member-not-active`、`member-suspended`、`password-expired`。退避等待中被擋下（`backoff`）**不寫稽核**，只進 90 天的登入紀錄（⚑D3）。
- `method`：沿用登入紀錄（`password`、`two-factor`、`reentry`、社群提供者）。敏感操作的第二因子錯誤目前不寫登入紀錄，稽核仍要寫，`method = reentry`。
- 內容只有時間、會員 Id、事件、原因、來源 IP；不含 Email、密碼、雜湊、驗證碼、權杖。取不到 IP 記 `unknown`。
- 不存在的帳號不寫。
- 密碼異動與稽核**同一個資料庫交易**；稽核表不存在時回 `503` `…/errors/audit-not-ready`，密碼不變、權杖不消耗。登入失敗的稽核寫入失敗只記錯誤日誌，不改變登入回應（⚑D4）。
- 查詢沿用 `GET /api/v1/admin/audit-logs`（`action`、`targetId` 篩選）；admin-web 的動作下拉加上這 4 項。

## Implementation Decisions

- 資料：`members.password_changed_at`（nullable，無密碼者為 null）、`password_histories`（member_id、password_hash、created_at）、`sessions.auth_method`、`VerificationTokenPurpose.ExpiredPasswordChange`（Payload 帶 Security Stamp 與 returnUrl）。
- 領域：`PasswordPolicy` 純函式（到期、提示期、保留筆數）；時間一律 `TimeProvider`。
- 舊密碼比對用 `IPasswordHasher.VerifyHashedPassword`（每組雜湊鹽值不同，不能直接比字串）。
- 登入紀錄失敗原因新增 `password-expired`。
- 前端（member-web）：到期強制頁 `/password-expired`、登入後提示、各改密碼表單顯示 `password-reused`。

## Testing Decisions

BDD＋WebApplicationFactory＋Testcontainers，時間以假時鐘推進或直接回填 `password_changed_at`。前端以瀏覽器驗證。

- `tests/IdentityApi.Tests/Features/PasswordHistory.feature`
- `tests/IdentityApi.Tests/Features/PasswordExpiry.feature`
- `tests/IdentityApi.Tests/Features/PasswordAudit.feature`
- `tests/IdentityApi.Tests/Features/OAuth/PasswordExpiryAuthorize.feature`

## Out of Scope

可調整的政策參數、管理員強制某人改密碼、到期 Email 通知、稽核查詢介面的會員搜尋、隱私聲明頁面（⚑D8）。

## 已知風險

- 既有帳號同一天起算，上線第 166～180 天會集中出現提示與強制變更。
- 稽核永久保存含 IP（個資），筆數隨惡意嘗試增加；只有 IP 限流與退避限制其速度。
- `audit_logs` 由 admin-api 建立：沒部署 admin-api 的環境無法改密碼（D4 選 A 時）。

## 待決事項

| 代號 | 問題 | 選項（★ 建議） |
|---|---|---|
| D1 | 社群登入的會員若另有到期密碼，OAuth 授權擋不擋 | ★A 依 Session 登入方式，社群登入的不擋／B 依帳號，有到期密碼一律擋 |
| D2 | 到期時仍有效的網頁 Session | ★A 只由 member-web 強制導向／B identity-api 同時封鎖其他會員端點／C 不處理，下次登入才擋 |
| D3 | 退避中被擋的請求是否寫永久稽核 | ★A 不寫（未比對任何憑據，且量由攻擊者控制）／B 全部寫 |
| D4 | 稽核表不存在時 | ★A 密碼異動回 503、登入失敗只記日誌／B 一律放行只記日誌／C identity-api 也能建立該表 |
| D5 | 到期強制變更是否撤銷第三方 Token | ★A 撤銷（與一般改密碼一致）／B 保留 |
| D6 | 行動端的「須變更密碼」訊號 | ★A `interaction_required` + `error_uri`／B 自訂錯誤碼 `password_change_required`／C 另外也讓第一方換票失敗 |
| D7 | 註冊時設定的密碼是否寫稽核 | ★A 不寫（議題只列改、重設、首次設定）／B 寫 |
| D8 | 隱私聲明（repo 內沒有此頁面） | ★A 由法務在站外更新，上線前確認／B member-web 註冊頁加一段告知文字 |
