# 管理員指派與撤銷（#111）

> **#123 之後**（規格 `openldap-integration.md` §6、ADR-0017）：本頁所有端點僅限啟用中且已啟用二階段驗證的 `super_admin`；新增超級管理員升級／降級；「至少一位」改指啟用中的超級管理員。

## 問題
除了首次啟動的初始設定頁（#107），指派或移除管理員只能直接改資料庫的 `members.role`，且不留稽核紀錄。

## 範圍
- 管理後台（`admin-web`）新增「管理員」頁：清單、以 Email 搜尋後指派、撤銷。
- API 由 `identity-api` 提供（會員資料屬於它）；`admin-web` 以同源代理把 `/api/v1/admin/administrators` 導到 `identity-api`，其餘 `/api/` 仍到 `admin-api`。
- 角色：`member`、`employee`、`admin`、`super_admin`；路徑 `member` ⇄ `admin` ⇄ `super_admin`，不可跳級。`employee` 帳號的建立屬 #127。
- 不做：邀請尚未註冊的 Email。手動改資料庫的方式保留（不寫稽核、不寄信）。停權／復權會員已由 #124 實作（見 `docs/specs/openldap-integration.md`）。

## API
契約見 `docs/specs/identity-api-v1.yaml` 的 `Administrators` 標籤。

| 方法與路徑 | 用途 | 成功 |
|---|---|---|
| `GET /api/v1/admin/administrators` | 管理員清單 | 200 |
| `GET /api/v1/admin/administrators/candidates?email=` | 以 Email 搜尋指派對象（完整 Email，不分大小寫） | 200 |
| `POST /api/v1/admin/administrators` | 指派（`memberId`、`currentPassword`） | 201 |
| `POST /api/v1/admin/administrators/revocations` | 撤銷（`memberId`、`currentPassword`） | 204 |
| `POST /api/v1/admin/administrators/super-admins` | 升級為超級管理員 | 201 |
| `POST /api/v1/admin/administrators/super-admins/revocations` | 降級為管理員 | 204 |

撤銷用固定路徑的 `POST`：密碼放在 body，且限流以「IP＋路徑」分流，路徑不可含會員 ID。

## 授權

### 誰能呼叫
全部端點要求：
1. **只接受 Bearer Access Token**；Session Cookie 一律 401（不必另做 CSRF 防護）。
2. Token 含 `admin_api` 範疇、`role` claim 為 `super_admin`、`sub` 為會員識別碼。
3. **必須帶 `sid`**（`admin-web` 的 Token 一定有；沒有者回 403），且該 Session 有效（ADR 0012 既有規則，失效回 401）。
4. **資料庫現值**：`sub` 會員目前 `role = super_admin`、狀態為 `Active` 且已啟用二階段驗證。

### 撤銷後立即失去權限
Access Token 效期 15 分鐘，只看 `role` claim 會讓被撤銷者在到期前仍能操作。作法：

| 位置 | 作法 |
|---|---|
| `identity-api` 管理員端點 | 每次請求查資料庫現值（上列第 3 點）；Session 已撤銷則先回 401 |
| `admin-api` 全部管理端點 | `Admin` 授權政策**新增**：必須帶 `sid`，且資料庫現值為啟用中的 `admin`，或已啟用二階段驗證的 `super_admin`、該 Session 屬於本人且未撤銷（兩服務共用資料庫），不符回 403。閒置與絕對期限不另查（Access Token 效期僅 15 分鐘） |
| `auth-server` 換票 | 撤銷時刷新 `SecurityStamp`，該會員在其他 Client 的 Refresh Token 與未兌換的 Authorization Code 失效（`admin-web` 不要求 `offline_access`，本來就沒有 Refresh Token） |
| Session Cookie | 撤銷時撤銷全部 Session |

不加快取，理由同 ADR 0002。`developer-api` 不使用 `role`，不需改。

**撤銷後短時間內再指派**：兩個服務都要求 `sid` 對應的 Session 未撤銷，而指派與撤銷都會撤銷全部 Session，所以撤銷前簽發的 Token 即使在效期內再次被指派也不會恢復可用。

## 指派與撤銷

### 重新輸入密碼
沿用 `PasswordReentryGuard`：與登入共用退避與帳號累計（退避中回 429；累計達上限停用密碼登入回 403）、寫入方式為 `reentry` 的登入紀錄；所有 `POST` 套用登入限流（429）。
- 密碼錯誤回 `400 invalid-current-password`（不用 401，避免前端誤判成登入逾期而重新導向）。
- 操作者沒有密碼（社群登入建立）回 `400 password-not-set`。

### 處理順序
0. 限流（429）：`UseRateLimiter` 在驗證之前，超量時早於 401／403。
1. 身分與授權（401／403）。
2. 欄位驗證（400）。
3. 撤銷自己 → `409 cannot-revoke-self`；降級自己 → `409 cannot-demote-self`（不比對密碼、不計次）。
4. 驗證操作者密碼（400／429／403）。
5. 開交易，取得 `pg_advisory_xact_lock(hashtext('administrator-roles'))`。
6. 鎖內重新讀取操作者：已不是啟用中且已啟用二階段驗證的超級管理員 → 403。
7. 鎖內重新讀取對象並檢查：

| 情況 | 回應 |
|---|---|
| 對象不存在 | `404 member-not-found` |
| 指派：已是 `admin` 或 `super_admin` | `409 already-administrator` |
| 指派：狀態非 `Active`（`Pending`、`Suspended`） | `409 member-not-active` |
| 撤銷：對象是超級管理員 | `409 super-administrator-must-be-demoted` |
| 撤銷：不是管理員 | `409 not-administrator` |
| 升級：員工（LDAP）帳號 | `409 employee-account-not-allowed` |
| 升級：已是超級管理員 | `409 already-super-administrator` |
| 升級：不是 `admin` | `409 not-administrator` |
| 升級：狀態非 `Active` | `409 member-not-active` |
| 降級：不是超級管理員 | `409 not-super-administrator` |

8. `audit_logs` 尚未建立（admin-api 未就緒）或稽核紀錄寫入被拒 → `503 audit-not-ready`，不做任何變更（比照 #107 的 `setup-not-ready`）。
9. 同一交易寫入下列全部，任一步失敗整個回滾（非預期錯誤回 500）。

密碼驗證一定在查對象之前：密碼錯誤時不透露對象是否存在。

### 成功時的效果（指派與撤銷相同）
- 更新 `members.role`、`updated_at`。
- 刷新對象的 `SecurityStamp`，撤銷其所有 Session（比照 #107），須重新登入。
- 寫入稽核紀錄：

| 欄位 | 值 |
|---|---|
| `action` | `admin.grant`／`admin.revoke`／`super_admin.grant`／`super_admin.revoke` |
| `actor_member_id`、`client_ip` | 操作者 |
| `target_type`／`target_id` | `member`／對象 ID |
| `before_json`／`after_json` | `{"role":"member"}`／`{"role":"admin"}`（撤銷相反） |
| `details_json` | `{"email":"對象 Email"}` |

- 通知信（Transactional Outbox）寄給對象：主旨「您已被指派為平台管理員」／「您的平台管理員權限已撤銷」／「您已被指派為超級管理員」／「您的超級管理員權限已撤銷」，內文含操作者 Email 與時間，不含密碼。

失敗的操作不寫稽核、不寄信。

### 不能移除最後一位超級管理員
撤銷、降級的操作者必須是啟用中的超級管理員且對象不能是自己，因此在步驟 5～6 的鎖與重新檢查下，完成後至少還有操作者一位。兩位超級管理員同時互相降級時只有一個成功，另一個在鎖內重查時回 403（若它晚到、Session 已先被撤銷，則在驗證階段回 401）。鎖內重查必須讀資料庫現值，不可用 EF 已追蹤的舊實體。不另設 `last-administrator` 錯誤碼（此情況到不了）。

### 停權中的管理者
`admin`／`super_admin` 但狀態非 `Active` 的會員：出現在清單、無法使用任何管理功能、可被撤銷或降級，且不算在「至少一位啟用中的超級管理員」內。

## 管理後台代理
`/api/v1/admin/administrators` 導到 `identity-api`：`nginx.conf` 以較長前綴的 `location` 處理；Vite 開發代理的規則必須排在 `/api` 之前。

## 管理後台畫面
- 導覽列新增「管理員」（`/administrators`）。
- 清單：顯示名稱、角色、Email、狀態；自己那列不可撤銷或降級並註明原因。
- 超級管理員列：「降級為管理員」按鈕。
- 管理員列：「撤銷」按鈕；啟用中且非員工（LDAP）帳號者另有「升為超級管理員」按鈕。
- 指派：輸入 Email 搜尋 → 顯示結果（非啟用中或已是管理員者不可指派並說明原因）→ 確認對話框輸入自己的密碼。
- 撤銷、升級、降級：確認對話框輸入自己的密碼。
- 錯誤以 Problem Details 的 `title` 顯示。
- 稽核紀錄頁的動作篩選加入 `admin.grant`、`admin.revoke`、`super_admin.grant`、`super_admin.revoke`。

## 驗收條件
- [ ] 僅啟用中的超級管理員能呼叫這些端點；一般會員、缺範疇、Cookie 皆被拒。
- [ ] 撤銷後，對象手上未過期的 Access Token 在 `identity-api` 與 `admin-api` 立即失效。
- [ ] 只能指派既有且啟用中的會員。
- [ ] 密碼錯誤不變更任何資料，且計入退避與帳號累計。
- [ ] 指派與撤銷都刷新 `SecurityStamp`、撤銷 Session、寫稽核、寄通知信。
- [ ] 不能撤銷自己；併發互相降級後仍至少一位超級管理員。
- [ ] 管理後台可完成清單、指派、撤銷。

## 測試
- BDD＋WebApplicationFactory＋Testcontainers：
  - `tests/IdentityApi.Tests/Features/AdministratorManagement.feature`
  - `tests/AdminApi.Tests/Features/AdminAccess.feature`（撤銷後失效情境）。`AdminApi.Tests` 以 extern alias 引用 `identity-api`，用它真正的 migration 建 `members`、`sessions`，不手寫表結構。
- `admin-web` 以瀏覽器驗證。

## 第二階段一併更新
`GLOSSARY.md`（Administrator、Audit Log）、`docs/state-machines.md` 與產圖腳本（新增 `member ⇄ admin` 角色狀態）、`docs/specs/api-scenarios.md` 場景 8，再跑 `npm run docs:build`。

---
Issue: https://github.com/yaochangyu/auth-platform/issues/111
