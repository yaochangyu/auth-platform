# ADR-0016：密碼相關事件永久寫入管理稽核紀錄

## 狀態

已接受（#113）。放寬 ADR-0012 的「登入 IP 保留 90 天、僅本人可查」。

## 背景

ADR-0012 的 `login_attempts` 只保留 90 天且僅本人可查。帳號遭盜用的調查常超過 90 天，管理方需要能查到某會員的登入失敗與密碼異動。

## 決定

- 既有帳號的登入失敗、改密碼、重設密碼、首次設定密碼寫入 `audit_logs`：時間、會員 Id、事件、失敗原因、來源 IP。
- **永久保存**，不清除；沿用資料庫觸發器禁止更新、刪除、清空。
- 平台管理員可查。
- `login_attempts` 的內容、90 天期限與僅本人可查**不變**；兩者是不同用途的兩份紀錄。
- 不含 Email、密碼、雜湊、驗證碼、權杖（例外：`member.email_void` 依 `openldap-integration.md` §5.12 保留原 Email 以供追查）；不存在的帳號不記；退避中與密碼登入停用後被擋下的請求不記。
- 登入失敗的 `actor` 是被嘗試的帳號，不代表操作者本人。
- 密碼異動與稽核同一交易，寫不進去時異動回 503。
- identity-api 直接寫入 admin-api 建立的 `audit_logs`（沿用管理員指派的做法）。

## 替代方案

- 延長 `login_attempts` 保留期：要改清除作業與本人查詢範圍，且表可改刪，不具稽核效力。
- 保存 1～3 年後清除：個資風險較低，但議題已定案永久保存。

## 後果

- 完整 IP（個資）無限期保存且管理員可見，隱私聲明（站外）須在上線前更新。
- 觸發器使單一會員的紀錄無法刪除；若日後有個資刪除請求，需另訂程序（例如移除觸發器的受控維運作業）。
- 表只增不減，需監看大小。
- 稽核紀錄列表會混入大量 `member.login_failed`，需以動作或對象篩選。

## 延伸決定（#192：開發者後台憑據與 OAuth 設定變更歷史）

- `developer-api` 亦比照 `identity-api` 直接寫入 `admin-api` 建立的 `audit_logs`（不另建 `developer_activity_logs` 資料表），涵蓋 `application.oauth_config_update`、`application.secret_issue`、`application.secret_revoke`、`application.api_key_issue` 與 `application.api_key_revoke`。
- 稽核 `INSERT` 與業務變更在同一資料庫交易執行；僅將該 `INSERT`（及開發者歷史查詢 `SELECT`）的 `DbException` 轉為 `503 Service Unavailable` 並回復交易。
- 紀錄內容嚴禁包含明文密鑰、雜湊、保護密文或自由輸入的 API Key 名稱；開發者端查詢以動作白名單過濾，並對 `application.suspend` 固定顯示操作者為「平台管理員」且僅輸出作廢數量，不洩漏停用原因與管理員個資／IP。
