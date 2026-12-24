# ADR-0017：員工／管理員密碼改由自建 OpenLDAP 管理，新增 super_admin

## 狀態

提議（#119）。規格見 [`docs/specs/openldap-integration.md`](../specs/openldap-integration.md)；其中 §13 的待確認事項定案後改為已接受。

## 背景

內部員工的帳號需要由目錄服務管理密碼。現況所有密碼雜湊都在 `members`，Email 唯一，角色只有 `member`、`admin`，任一管理員都能指派另一位管理員，且沒有會員停權功能。

## 決定

- 平台自建 OpenLDAP（docker-compose、資料 volume），只在內部網路、只走 TLS，只有 identity-api 連線。
- LDAP 只給內部員工**新建**帳號。`members.auth_source` 建立後不變，不做任一方向的轉換，沒有 fallback。
- 同一 Email 可有一般帳號（資料庫）與員工帳號（LDAP）兩筆，唯一性改為 `(email, auth_source)`；登入分一般與員工兩個入口。忘記密碼與社群登入屬一般帳號。
- 角色：`member`、`employee`、`admin`、`super_admin`。`super_admin` 管理管理員與員工帳號、含 `admin` 的權限、一律資料庫來源、強制 2FA；升版時既有 `admin` 全部升為 `super_admin`。
- `admin`、`super_admin` 可停權員工與一般會員。
- ppolicy 負責品質、歷史、180 天到期（寬限 0）、首次／重設後強制變更與停用（`pwdEndTime`）；退避、稽核、Session、2FA 留在應用程式。
- 到期者無法以本人身分改密碼，改走 Email 重設；僅到期時開放，其他情況由 `super_admin` 重設，臨時密碼畫面顯示一次。
- 本人改密碼用本人身分；重設用僅有寫入權（非 `manage`、非 rootdn）的服務帳號。
- LDAP 與資料庫無共同交易：先在資料庫交易內寫稽核，再寫 LDAP，最後提交；以定期比對收斂差異。
- 密碼的特殊符號定義為 ASCII 標點（所有帳號）。

## 後果

- 多一個有狀態的服務要部署、備份、監控；identity-api 需要 `libldap2`。
- LDAP 故障時員工入口回 503；一般帳號與既有 Session 不受影響。
- Email 不再能單獨識別帳號：所有依 Email 查找的地方都要指定來源（規格 §12.1）；第三方會看到兩個 `sub` 有相同 `email`。
- 到期的員工在登入畫面只看到一般的帳密錯誤，需靠固定提示走到期重設。
- `password_hash` 為空不再代表「沒有密碼」。
- `admin` 失去指派／撤銷管理員的權限（改變 #111）。
- identity-api 與 admin-api 必須同批部署；回復舊版前須停用員工帳號並解除重複 Email（規格 §10.2）。

## 替代方案

- 串接公司既有的目錄服務：#119 已定案自建。
- LDAP 失敗時改驗資料庫：兩份密碼並存，停用與改密碼無法保證生效；不做。
- 既有管理員轉換為 LDAP 帳號：原列於 #119，改為只新建員工帳號。
- 一個 Email 一個帳號：定案允許兩個，讓員工保留原本的一般會員身分。
- 到期由應用程式判斷、LDAP 不設 `pwdMaxAge`：LDAP 本身不擋到期；不採。
- 鎖定交給 ppolicy：會與 ADR-0015 的退避重複；關閉。
