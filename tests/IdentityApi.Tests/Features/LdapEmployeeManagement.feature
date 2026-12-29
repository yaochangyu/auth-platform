@ldap @ldap-employee-mgmt
Feature: super_admin 重設員工密碼、修改員工 Email 與停權／復權同步 OpenLDAP
  身為平台超級管理員（super_admin）或管理員
  我希望能在後台重設員工密碼、修改員工 Email，並在停權／復權員工時同步寫入或清除 OpenLDAP 的 pwdEndTime
  以便員工帳號狀態與密碼生命週期在資料庫與目錄服務之間保持一致

  # #128；規格 docs/specs/openldap-integration.md §5.6、§5.7、§5.9、§5.12、§6；ADR-0017、ADR-0018。

  Background:
    Given 全新隔離環境啟動的測試伺服器與 OpenLDAP
    And 隔離環境已建立超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  # ---- 存取控制：重設員工密碼與修改員工 Email ----

  Scenario Outline: 非啟用中且已啟用二階段驗證的 super_admin 無法重設員工密碼或修改員工 Email
    Given 隔離環境已存在 Active LDAP 員工 "target.staff@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 在隔離環境以 <呼叫者> 呼叫員工管理端點 "<端點>"
    Then 隔離環境回應狀態碼應為 <狀態碼>
    And 隔離環境回應應為 Problem Details
    And 隔離環境員工 "target.staff@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄

    Examples:
      | 呼叫者                             | 端點       | 狀態碼 |
      | 未帶任何憑證                       | 重設密碼   | 401    |
      | 超級管理員的 Session Cookie        | 重設密碼   | 401    |
      | 一般會員的 Access Token            | 重設密碼   | 403    |
      | employee 的 Access Token           | 重設密碼   | 403    |
      | admin 的 Access Token              | 重設密碼   | 403    |
      | 未啟用二階段驗證的超級管理員 Token | 重設密碼   | 403    |
      | 缺少 admin_api 範疇的超級管理員    | 重設密碼   | 403    |
      | 沒有 sid 的超級管理員 Token        | 重設密碼   | 403    |
      | 已停權的超級管理員 Token           | 重設密碼   | 403    |
      | Session 已撤銷的超級管理員 Token   | 重設密碼   | 401    |
      | 未帶任何憑證                       | 修改 Email | 401    |
      | 超級管理員的 Session Cookie        | 修改 Email | 401    |
      | 一般會員的 Access Token            | 修改 Email | 403    |
      | employee 的 Access Token           | 修改 Email | 403    |
      | admin 的 Access Token              | 修改 Email | 403    |
      | 未啟用二階段驗證的超級管理員 Token | 修改 Email | 403    |
      | 缺少 admin_api 範疇的超級管理員    | 修改 Email | 403    |
      | 沒有 sid 的超級管理員 Token        | 修改 Email | 403    |
      | 已停權的超級管理員 Token           | 修改 Email | 403    |
      | Session 已撤銷的超級管理員 Token   | 修改 Email | 401    |

  # ---- super_admin 重設員工密碼（§5.6） ----

  Scenario: 重設員工密碼時目前密碼錯誤回 400，對象非 LDAP 員工回 409，找不到對象回 404，皆無副作用
    Given 隔離環境已存在 Active 一般資料庫會員 "db.user@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active LDAP 員工 "reset.err@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "Wrong@2026!" 重設員工 "reset.err@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 400
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 隔離環境員工 "reset.err@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設會員 "db.user@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-required"
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設不存在會員的密碼
    Then 隔離環境回應狀態碼應為 404
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄

  Scenario: 連續輸錯密碼重設員工密碼與修改員工 Email 皆觸發退避 429
    Given 隔離環境已存在 Active LDAP 員工 "backoff.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 連續輸錯密碼呼叫重設員工密碼端點 "backoff.emp@1111.com.tw" 達退避上限
    Then 隔離環境回應狀態碼應為 429
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    When 超級管理員 "root@1111.com.tw" 連續輸錯密碼呼叫修改員工 Email 端點 "backoff.emp@1111.com.tw" 達退避上限
    Then 隔離環境回應狀態碼應為 429
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario: 稽核資料表不存在時，重設員工密碼與修改員工 Email 皆回 503 audit-not-ready 且 LDAP 不動
    Given 隔離環境已存在 Active LDAP 員工 "noaudit.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已移除 audit_logs 資料表
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "noaudit.emp@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 隔離環境員工 "noaudit.emp@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "noaudit.emp@1111.com.tw" 的 Email 改為 "noaudit.new@1111.com.tw"
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 隔離環境 OpenLDAP 中該員工的 mail 應為 "noaudit.emp@1111.com.tw"

  Scenario: super_admin 成功重設 Active 員工密碼：臨時密碼只回傳一次、撤銷全部 Session／第三方 Token／退避、寫入稽核與通知信、OpenLDAP 設 pwdReset TRUE
    Given 隔離環境已存在 Active LDAP 員工 "reset.ok@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "reset.ok@1111.com.tw" 已有登入 Session、信任裝置、未用權杖、第三方 Refresh Token 與登入失敗退避
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "reset.ok@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應標頭應包含 Cache-Control "no-store"
    And 隔離環境重設密碼回應應包含非空臨時密碼
    And 隔離環境員工 "reset.ok@1111.com.tw" 的 Session、信任裝置、未用權杖、第三方 Refresh Token 與登入退避應已清除且 SecurityStamp 已輪替
    And 隔離環境 OpenLDAP 中 "reset.ok@1111.com.tw" 的 pwdReset 應為 TRUE
    And 隔離環境應有 1 筆 "member.ldap_password_reset" 稽核紀錄，操作者為 "root@1111.com.tw"、對象為 "reset.ok@1111.com.tw"、authSource 為 "ldap" 且不含密碼
    And 隔離環境寄信佇列應有給 "reset.ok@1111.com.tw" 的重設通知信且不含臨時密碼
    When 在隔離環境以 "reset.ok@1111.com.tw" 與重設後的臨時密碼呼叫登入 API
    Then 隔離環境回應狀態碼應為 403
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

  Scenario: LDAP 來源的 admin 也可由 super_admin 重設密碼與修改 Email
    Given 隔離環境已存在 Active LDAP 來源管理員 "ldap.admin@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "ldap.admin@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 200
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "ldap.admin@1111.com.tw" 的 Email 改為 "ldap.admin.new@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境 OpenLDAP 中該員工的 mail 應為 "ldap.admin.new@1111.com.tw"

  Scenario: 停用中的 LDAP 員工也可重設密碼，但狀態維持 Suspended 且不解除 pwdEndTime
    Given 隔離環境已存在 Suspended LDAP 員工 "reset.susp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "reset.susp@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境員工 "reset.susp@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    And 隔離環境 OpenLDAP 中 "reset.susp@1111.com.tw" 仍應有 pwdEndTime 且 pwdReset 為 TRUE

  @isolated
  Scenario: OpenLDAP 故障時重設員工密碼回 503 且資料庫不留任何變更
    Given 隔離環境已存在 Active LDAP 員工 "reset.503@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "reset.503@1111.com.tw" 已有登入 Session、信任裝置、未用權杖與登入失敗退避
    When 隔離環境停止 OpenLDAP 服務
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "reset.503@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 隔離環境員工 "reset.503@1111.com.tw" 的所有資料庫狀態、退避、通知信與 PasswordChangedAt 應完全未變且無 "member.ldap_password_reset" 稽核

  # ---- 員工停權與復權同步 OpenLDAP（§5.7） ----

  Scenario: 停權 LDAP 員工時寫入 OpenLDAP pwdEndTime 使 LDAP bind 失敗，復權時清除 pwdEndTime 並恢復 bind
    Given 隔離環境已存在 Active LDAP 員工 "susp.sync@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權員工 "susp.sync@1111.com.tw"，原因為 "離職停用"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    And 隔離環境員工 "susp.sync@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    And 隔離環境 OpenLDAP 中 "susp.sync@1111.com.tw" 應有 pwdEndTime
    And 以 "susp.sync@1111.com.tw" 與密碼 "Ld@pPass2026!" 直接向隔離環境 OpenLDAP bind 應因帳密錯誤 49 失敗
    And 隔離環境針對 "susp.sync@1111.com.tw" 的 "member.disable" 稽核 details 應包含 authSource "ldap"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權員工 "susp.sync@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境員工 "susp.sync@1111.com.tw" 在資料庫的狀態應維持 "Active"
    And 隔離環境 OpenLDAP 中 "susp.sync@1111.com.tw" 不應有 pwdEndTime
    And 以 "susp.sync@1111.com.tw" 與密碼 "Ld@pPass2026!" 直接向隔離環境 OpenLDAP bind 應成功
    And 隔離環境針對 "susp.sync@1111.com.tw" 的 "member.enable" 稽核 details 應包含 authSource "ldap"

  Scenario: 復權 LDAP 員工時稽核寫入被拒，回 503 且 OpenLDAP pwdEndTime 不得被清除
    Given 隔離環境已存在 Active LDAP 員工 "susp.audit@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權員工 "susp.audit@1111.com.tw"，原因為 "離職停用"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    Given 隔離環境資料庫設定在寫入 "member.enable" 稽核時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權員工 "susp.audit@1111.com.tw"
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 隔離環境員工 "susp.audit@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    And 隔離環境應無針對 "susp.audit@1111.com.tw" 的 "member.enable" 稽核與復權通知信
    And 隔離環境 OpenLDAP 中 "susp.audit@1111.com.tw" 應有 pwdEndTime
    And 以 "susp.audit@1111.com.tw" 與密碼 "Ld@pPass2026!" 直接向隔離環境 OpenLDAP bind 應因帳密錯誤 49 失敗

  @isolated
  Scenario: OpenLDAP 故障時停權員工仍生效並標示目錄尚未同步，復權則回 503 且維持 Suspended 無稽核與通知信；資料庫會員則不受影響
    Given 隔離環境已存在 Active LDAP 員工 "susp.503@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Active 一般資料庫會員 "db.susp.503@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 隔離環境停止 OpenLDAP 服務
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權員工 "susp.503@1111.com.tw"，原因為 "緊急停權"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 false
    And 隔離環境員工 "susp.503@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權員工 "susp.503@1111.com.tw"
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 隔離環境員工 "susp.503@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    And 隔離環境應無針對 "susp.503@1111.com.tw" 的 "member.enable" 稽核與復權通知信
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權一般會員 "db.susp.503@1111.com.tw"，原因為 "資料庫測試"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權一般會員 "db.susp.503@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200

  # ---- super_admin 修改員工 Email（§5.9） ----

  Scenario: 建立員工與修改員工 Email 皆拒收非 ASCII Email，回 400
    Given 隔離環境已存在 Active LDAP 員工 "ascii.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 隔離環境超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "王小明@1111.com.tw"，顯示名稱 "王小明"
    Then 隔離環境回應狀態碼應為 400
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "ascii.emp@1111.com.tw" 的 Email 改為 "王小明@1111.com.tw"
    Then 隔離環境回應狀態碼應為 400

  Scenario: 修改員工 Email 拒收 @void.invalid、只改大小寫回 400 email-unchanged、密碼錯誤回 400、非 LDAP 帳號回 409，皆無副作用
    Given 隔離環境已存在 Active 一般資料庫會員 "db.email@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active LDAP 員工 "emp.err@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.err@1111.com.tw" 的 Email 改為 "bad@void.invalid"
    Then 隔離環境回應狀態碼應為 400
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.err@1111.com.tw" 的 Email 改為 "EMP.ERR@1111.COM.TW"
    Then 隔離環境回應狀態碼應為 400
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/email-unchanged"
    When 超級管理員 "root@1111.com.tw" 以密碼 "Wrong@2026!" 將員工 "emp.err@1111.com.tw" 的 Email 改為 "new.err@1111.com.tw"
    Then 隔離環境回應狀態碼應為 400
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄
    And 隔離環境員工 "emp.err@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將會員 "db.email@1111.com.tw" 的 Email 改為 "new.db@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-required"
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄

  Scenario: super_admin 成功修改員工 Email：清驗證狀態、作廢舊權杖、撤銷 Session 與第三方 Token、清空信任裝置、稽核、通知新舊信箱、更新 LDAP mail 且新舊 Email 登入行為正確
    Given 隔離環境已存在 Active 且已驗證的 LDAP 員工 "old.mail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "old.mail@1111.com.tw" 已有登入 Session、信任裝置、未用權杖與第三方 Refresh Token
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "old.mail@1111.com.tw" 的 Email 改為 "new.mail@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    And 隔離環境員工的新 Email "new.mail@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空
    And 隔離環境該員工的舊 Session、信任裝置、未用權杖與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 隔離環境 OpenLDAP 中該員工的 mail 應為 "new.mail@1111.com.tw"
    And 隔離環境應有 1 筆 "member.email_change" 稽核紀錄，操作者為 "root@1111.com.tw"、對象為該員工、authSource 為 "ldap" 且不含密碼與新舊 Email "old.mail@1111.com.tw"、"new.mail@1111.com.tw"
    And 隔離環境寄信佇列應同時有給 "old.mail@1111.com.tw" 與 "new.mail@1111.com.tw" 的通知信
    When 在隔離環境以 Email "old.mail@1111.com.tw" 與密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 隔離環境回應狀態碼應為 401
    When 在隔離環境以 Email "new.mail@1111.com.tw" 與密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 隔離環境回應狀態碼應為 200

  Scenario: 修改員工 Email 撞到另一名員工（不附佔用者）與撞到已驗證會員（附佔用者且不可作廢）皆回 409
    Given 隔離環境已存在 Active LDAP 員工 "emp.src@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Active LDAP 員工 "emp.taken@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Active 一般資料庫會員 "verified.taken@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.src@1111.com.tw" 的 Email 改為 "emp.taken@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And 隔離環境 409 回應不應包含佔用者欄位
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.src@1111.com.tw" 的 Email 改為 "verified.taken@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And 隔離環境 409 回應應包含佔用者欄位且 emailVerified 為 true
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.src@1111.com.tw" 的 Email 改為 "verified.taken@1111.com.tw" 並強制指定作廢該已驗證會員
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"

  Scenario: 修改員工 Email 撞到未驗證一般帳號時回 409 佔用資訊，帶入 releaseUnverifiedMemberId 可於同交易作廢並完成修改
    Given 隔離環境已存在 Active LDAP 員工 "emp.move@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Pending 未驗證一般帳號 "unverified.target@1111.com.tw"，密碼為 "P@ssw0rd2026!" 且持有未用權杖
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.move@1111.com.tw" 的 Email 改為 "unverified.target@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.move@1111.com.tw" 的 Email 改為 "unverified.target@1111.com.tw" 並作廢佔用者
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境員工的新 Email "unverified.target@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空
    And 隔離環境原佔用者的 Email 應已改為 "@void.invalid" 保留網域、狀態維持 "Pending" 且未用權杖已失效
    And 隔離環境應有 1 筆 "member.email_void" 稽核紀錄，reason 為 "employee_email_change"

  # #173：稽核資料表正常、作廢 Email 途中的其他資料庫錯誤，不得回報「稽核未就緒」。
  Scenario: 修改員工 Email 作廢佔用者途中發生與稽核無關的資料庫錯誤時照實回 500
    Given 隔離環境已存在 Active LDAP 員工 "emp.fault@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Pending 未驗證一般帳號 "fault.target@1111.com.tw"，密碼為 "P@ssw0rd2026!" 且持有未用權杖
    And 隔離環境資料庫設定在刪除信任裝置時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.fault@1111.com.tw" 的 Email 改為 "fault.target@1111.com.tw" 並作廢佔用者
    Then 隔離環境回應狀態碼應為 500
    And 隔離環境員工 "emp.fault@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    And 隔離環境原佔用者的 Email 應仍為 "fault.target@1111.com.tw"
    And 隔離環境應無 "member.email_void" 與 "member.email_change" 稽核紀錄

  Scenario: 修改員工 Email 時寫入 member.email_void 稽核失敗仍回稽核未就緒
    Given 隔離環境已存在 Active LDAP 員工 "emp.audit@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Pending 未驗證一般帳號 "audit.target@1111.com.tw"，密碼為 "P@ssw0rd2026!" 且持有未用權杖
    And 隔離環境資料庫設定在寫入 "member.email_void" 稽核時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.audit@1111.com.tw" 的 Email 改為 "audit.target@1111.com.tw" 並作廢佔用者
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 隔離環境原佔用者的 Email 應仍為 "audit.target@1111.com.tw"

  @isolated
  Scenario: OpenLDAP 故障時修改員工 Email 資料庫仍生效並標示目錄尚未同步
    Given 隔離環境已存在 Active LDAP 員工 "email.503@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 隔離環境停止 OpenLDAP 服務
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "email.503@1111.com.tw" 的 Email 改為 "email.503.new@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 false
    And 隔離環境員工的新 Email "email.503.new@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空

  # ---- #216：收斂角色鎖、稽核寫入與稽核表檢查前的保護 ----

  Scenario Outline: 取不到角色鎖時重設密碼與修改 Email 回 500 且不做任何變更
    Given 隔離環境已存在 Active LDAP 員工 "lock.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 目前資料庫取得角色鎖會失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <操作>
    Then 隔離環境回應狀態碼應為 500
    And 隔離環境員工 "lock.emp@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄

    Examples:
      | 操作                                                           |
      | 重設員工 "lock.emp@1111.com.tw" 的密碼                         |
      | 將員工 "lock.emp@1111.com.tw" 的 Email 改為 "lock.new@1111.com.tw" |

  Scenario Outline: 取得角色鎖的當下操作者失去超級管理員身分，重設密碼與修改 Email 不生效
    Given 隔離環境已存在 Active LDAP 員工 "demote.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 取得角色鎖的當下把 "root@1111.com.tw" 改為 "admin"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <操作>
    Then 隔離環境回應狀態碼應為 403
    And 隔離環境員工 "demote.emp@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變
    And 隔離環境應無 "member.ldap_password_reset" 與 "member.email_change" 稽核紀錄

    Examples:
      | 操作                                                               |
      | 重設員工 "demote.emp@1111.com.tw" 的密碼                           |
      | 將員工 "demote.emp@1111.com.tw" 的 Email 改為 "demote.new@1111.com.tw" |

  Scenario Outline: 稽核資料表不存在時重設密碼與修改 Email 在任何寫入之前就回 503
    Given 隔離環境已存在 Active LDAP 員工 "early.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已移除 audit_logs 資料表
    And 寫入資料表 "outbox_messages" 會被拒絕
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <操作>
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"

    Examples:
      | 操作                                                             |
      | 重設員工 "early.emp@1111.com.tw" 的密碼                          |
      | 將員工 "early.emp@1111.com.tw" 的 Email 改為 "early.new@1111.com.tw" |

  Scenario Outline: 重設密碼與修改 Email 的稽核寫入被拒時回 503 且全部回復
    Given 隔離環境已存在 Active LDAP 員工 "audit.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "audit.emp@1111.com.tw" 已有登入 Session、信任裝置、未用權杖與登入失敗退避
    And 隔離環境資料庫設定在寫入 "<稽核動作>" 稽核時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <操作>
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 隔離環境員工 "audit.emp@1111.com.tw" 的所有資料庫狀態、退避、通知信與 PasswordChangedAt 應完全未變且無 "<稽核動作>" 稽核
    And 隔離環境員工 "audit.emp@1111.com.tw" 仍應以原密碼 "Ld@pPass2026!" 向 OpenLDAP bind 成功且 mail 未變

    Examples:
      | 稽核動作                   | 操作                                                             |
      | member.ldap_password_reset | 重設員工 "audit.emp@1111.com.tw" 的密碼                          |
      | member.email_change        | 將員工 "audit.emp@1111.com.tw" 的 Email 改為 "audit.new@1111.com.tw" |

  # 密碼事件把 IPv4-mapped 位址轉回 IPv4。
  Scenario: 重設員工密碼的稽核逐欄內容
    Given 隔離環境已存在 Active LDAP 員工 "row.emp@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 受測伺服器看到的直接連線來源位址為 "::ffff:198.51.100.23"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "row.emp@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 200
    And 稽核紀錄 "member.ldap_password_reset" 逐欄應為
      | 欄位            | 值                             |
      | occurred_at     | 現在                           |
      | actor_member_id | {會員:root@1111.com.tw}        |
      | client_ip       | 198.51.100.23                  |
      | target_type     | member                         |
      | target_id       | {會員:row.emp@1111.com.tw}     |
      | before_json     | (無)                           |
      | after_json      | (無)                           |
      | details_json    | {"authSource":"ldap"}          |
