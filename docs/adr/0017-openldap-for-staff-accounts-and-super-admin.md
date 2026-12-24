# ADR-0017：員工／管理員密碼改由自建 OpenLDAP 管理，新增 super_admin

## 狀態

提議（#119）。規格見 [`docs/specs/openldap-integration.md`](../specs/openldap-integration.md)；其中 §13 的待決事項定案後才改為已接受。

## 背景

員工與管理員帳號需要由目錄服務管理密碼。現況所有密碼雜湊都在 `members`，角色只有 `member`、`admin`，任一管理員都能指派另一位管理員。

## 決定

- 平台自建 OpenLDAP（docker-compose、資料 volume），只在內部網路、只走 TLS。
- 每個帳號以 `members.auth_source` 指定密碼來源，沒有 fallback。會員、角色、狀態仍以 PostgreSQL 為準。
- 退避、稽核、Session、2FA 留在應用程式；ppolicy 只負責密碼品質、歷史、首次／重設後強制變更與停用（`pwdEndTime`）。180 天到期由應用程式判斷（規格 Q1 的建議方案，待決）。
- 只有 identity-api 連 LDAP。本人改密碼用本人身分；重設用僅有寫入權（非 `manage`、非 rootdn）的服務帳號。
- 到期狀態鏡像到 `members.password_changed_at`，授權流程不查 LDAP。
- LDAP 與資料庫無共同交易：先在資料庫交易內寫稽核，再寫 LDAP，最後提交；以定期比對收斂差異。
- 新增 `super_admin`：管理管理員與 LDAP 帳號、一律資料庫來源、強制 2FA；升版時既有 `admin` 全部升為 `super_admin`。

## 後果

- 多一個有狀態的服務要部署、備份、監控；identity-api 需要 `libldap2`。
- LDAP 故障時 LDAP 帳號無法以密碼登入或做敏感操作；資料庫帳號與既有 Session 不受影響。
- `password_hash` 為空不再代表「沒有密碼」，所有相關流程都要改看 `auth_source`。
- `admin` 失去指派／撤銷管理員的權限（改變 #111）。
- identity-api 與 admin-api 必須同批部署；回復舊版前須先處理 LDAP 帳號（規格 §10.2）。

## 替代方案

- 串接公司既有的目錄服務：#119 已定案自建。
- LDAP 失敗時改驗資料庫：兩份密碼並存，停用與改密碼無法保證生效；已定案不做。
- 全部會員放 LDAP：一般會員沒有需求，且社群登入、Email 自助重設要重做。
- 鎖定交給 ppolicy：會與 ADR-0015 的退避重複，已定案關閉。
- 到期交給 ppolicy（`pwdMaxAge`）：寬限 0 下到期帳號無法以本人身分改密碼（規格 Q1）。
