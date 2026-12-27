# ADR-0017：員工／管理員密碼改由自建 OpenLDAP 管理，新增 super_admin

## 狀態

已接受（#119，2026-12-25）。OpenLDAP 部署已由 #120 完成，`super_admin` 角色與管理員管理已由 #123 實作，LDAP 整合已由 #125～#128 完成。規格見 [`docs/specs/openldap-integration.md`](../specs/openldap-integration.md)。

## 背景

內部員工的帳號需要由目錄服務管理密碼。現況所有密碼雜湊都在 `members`，Email 唯一，角色只有 `member`、`admin`，任一管理員都能指派另一位管理員，且沒有會員停權功能。

## 決定

- 平台自建 OpenLDAP（docker-compose、資料 volume），只在內部網路、只走 TLS，只有 identity-api 連線。
- LDAP 只給內部員工**新建**帳號。`members.auth_source` 建立後不變，不做任一方向的轉換，沒有 fallback。
- Email 全域唯一（`lower(email)`），一般與員工帳號不共用；單一登入頁，由帳號的 `auth_source` 決定比對方式。員工 Email 走社群登入一律拒絕。
- 角色：`member`、`employee`、`admin`、`super_admin`。`super_admin` 管理管理員與員工帳號、含 `admin` 的權限、一律資料庫來源、強制 2FA；升版時既有 `admin` 全部升為 `super_admin`。
- `admin`、`super_admin` 可停權員工與一般會員；管理者須先撤銷或降級才能停權。
- 停權連帶對其 `Active` 的開發者應用執行緊急斷路。斷路邏輯抽為共用，identity-api 在停權交易內直接寫 developer-api 的兩張表。復權不自動恢復應用。
- 員工 Email 驗證前 `email_verified = false`，另發 `account_type` claim；員工不可自行改 Email。
- 同一瀏覽器只保留一個登入：換人登入即撤銷舊 Session；第三方 Token 綁定 Session（[ADR-0018](./0018-bind-third-party-tokens-to-session.md)）。
- ppolicy 負責品質、歷史、180 天到期（寬限 0）、首次／重設後強制變更與停用（`pwdEndTime`）；退避、稽核、Session、2FA 留在應用程式。
- 到期者無法以本人身分改密碼，改走 Email 重設；僅到期時開放，其他情況由 `super_admin` 重設，臨時密碼畫面顯示一次。
- 本人改密碼用本人身分；重設用僅有寫入權（非 `manage`、非 rootdn）的服務帳號。
- LDAP 與資料庫無共同交易：先在資料庫交易內寫稽核，再寫 LDAP，最後提交；以定期比對收斂差異（例外：建立員工帳號依規格 §5.5 先寫 LDAP 取得 `entryUUID` 後再寫資料庫與 `member.ldap_create` 稽核，資料庫失敗時補償刪除 LDAP 條目）。
- 密碼的特殊符號定義為 ASCII 標點（所有帳號）。

## 後果

- 多一個有狀態的服務要部署、備份、監控；identity-api 需要 `libldap2`。
- LDAP 故障時員工帳號登入回 503（外部可藉此得知是員工帳號）；一般帳號與既有 Session 不受影響。
- 公司 Email 被一般帳號佔用時：已驗證者由本人改 Email；未驗證者由 `super_admin` 在建立員工帳號的同一交易內作廢（換成 `@void.invalid`，不停權、不刪除）。已驗證但無法聯絡的佔用者沒有處理手段（規格 §5.12）。
- 到期的員工在登入畫面只看到一般的帳密錯誤，需靠固定提示走到期重設。
- `password_hash` 為空不再代表「沒有密碼」。
- `admin` 失去指派／撤銷管理員的權限（改變 #111）。
- 單一登入無法終止第三方自己的登入 Session（規格 §5.10）。
- 復權後開發者應用須逐一取消停用，已作廢的金鑰、授權、Token 不復原。
- identity-api 與 admin-api 必須同批部署；回復舊版前須停用員工帳號並解除重複 Email（規格 §10.2）。

## 替代方案

- 串接公司既有的目錄服務：#119 已定案自建。
- LDAP 失敗時改驗資料庫：兩份密碼並存，停用與改密碼無法保證生效；不做。
- 既有管理員轉換為 LDAP 帳號：原列於 #119，改為只新建員工帳號。
- 停權時由 admin-api 另行斷路（兩次呼叫）：停權與斷路不在同一交易，可能只做一半；不採。
- 同一 Email 允許一般與員工兩個帳號、分兩個登入入口：曾採用後撤回；依 Email 查找的路徑都要分來源，第三方會看到兩個 `sub` 有相同 `email`。
- 到期由應用程式判斷、LDAP 不設 `pwdMaxAge`：LDAP 本身不擋到期；不採。
- 鎖定交給 ppolicy：會與 ADR-0015 的退避重複；關閉。
