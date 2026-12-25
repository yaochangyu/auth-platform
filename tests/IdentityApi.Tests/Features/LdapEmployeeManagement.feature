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
      | 未帶任何憑證                       | 修改 Email | 401    |
      | 超級管理員的 Session Cookie        | 修改 Email | 401    |
      | 一般會員的 Access Token            | 修改 Email | 403    |
      | employee 的 Access Token           | 修改 Email | 403    |
      | admin 的 Access Token              | 修改 Email | 403    |
      | 未啟用二階段驗證的超級管理員 Token | 修改 Email | 403    |
      | 缺少 admin_api 範疇的超級管理員    | 修改 Email | 403    |
      | 沒有 sid 的超級管理員 Token        | 修改 Email | 403    |

  # ---- super_admin 重設員工密碼（§5.6） ----

  Scenario: 重設員工密碼時目前密碼錯誤回 400，對象非 LDAP 員工回 409，找不到對象回 404
    Given 隔離環境已存在 Active 一般資料庫會員 "db.user@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active LDAP 員工 "reset.err@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "Wrong@2026!" 重設員工 "reset.err@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 400
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設會員 "db.user@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-required"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設不存在會員的密碼
    Then 隔離環境回應狀態碼應為 404
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"

  Scenario: super_admin 成功重設 Active 員工密碼：臨時密碼只回傳一次、撤銷全部 Session 與權杖、寫入稽核與通知信、OpenLDAP 設 pwdReset TRUE
    Given 隔離環境已存在 Active LDAP 員工 "reset.ok@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "reset.ok@1111.com.tw" 已有登入 Session、信任裝置、未用權杖與登入失敗退避
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "reset.ok@1111.com.tw" 的密碼
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應標頭應包含 Cache-Control "no-store"
    And 隔離環境重設密碼回應應包含非空臨時密碼
    And 隔離環境員工 "reset.ok@1111.com.tw" 的 Session、信任裝置、未用權杖與登入退避應已清除且 SecurityStamp 已輪替
    And 隔離環境 OpenLDAP 中 "reset.ok@1111.com.tw" 的 pwdReset 應為 TRUE
    And 隔離環境應有 1 筆 "member.ldap_password_reset" 稽核紀錄，對象為 "reset.ok@1111.com.tw" 且不含密碼
    And 隔離環境寄信佇列應有給 "reset.ok@1111.com.tw" 的重設通知信且不含臨時密碼
    When 在隔離環境以 "reset.ok@1111.com.tw" 與重設後的臨時密碼呼叫登入 API
    Then 隔離環境回應狀態碼應為 403
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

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
    And 隔離環境員工 "reset.503@1111.com.tw" 的舊 Session 應仍有效且無 "member.ldap_password_reset" 稽核

  # ---- 員工停權與復權同步 OpenLDAP（§5.7） ----

  Scenario: 停權 LDAP 員工時寫入 OpenLDAP pwdEndTime 使 LDAP bind 失敗，復權時先清除 pwdEndTime 並恢復 bind
    Given 隔離環境已存在 Active LDAP 員工 "susp.sync@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權員工 "susp.sync@1111.com.tw"，原因為 "離職停用"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    And 隔離環境員工 "susp.sync@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    And 隔離環境 OpenLDAP 中 "susp.sync@1111.com.tw" 應有 pwdEndTime
    And 以 "susp.sync@1111.com.tw" 與密碼 "Ld@pPass2026!" 直接向隔離環境 OpenLDAP bind 應失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權員工 "susp.sync@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境員工 "susp.sync@1111.com.tw" 在資料庫的狀態應維持 "Active"
    And 隔離環境 OpenLDAP 中 "susp.sync@1111.com.tw" 不應有 pwdEndTime
    And 以 "susp.sync@1111.com.tw" 與密碼 "Ld@pPass2026!" 直接向隔離環境 OpenLDAP bind 應成功

  @isolated
  Scenario: OpenLDAP 故障時停權員工仍生效並標示目錄尚未同步，復權則回 503 且維持 Suspended
    Given 隔離環境已存在 Active LDAP 員工 "susp.503@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 隔離環境停止 OpenLDAP 服務
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權員工 "susp.503@1111.com.tw"，原因為 "緊急停權"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 false
    And 隔離環境員工 "susp.503@1111.com.tw" 在資料庫的狀態應維持 "Suspended"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權員工 "susp.503@1111.com.tw"
    Then 隔離環境回應狀態碼應為 503
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 隔離環境員工 "susp.503@1111.com.tw" 在資料庫的狀態應維持 "Suspended"

  # ---- super_admin 修改員工 Email（§5.9） ----

  Scenario: 修改員工 Email 拒收 @void.invalid、密碼錯誤回 400、非 LDAP 帳號回 409
    Given 隔離環境已存在 Active 一般資料庫會員 "db.email@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active LDAP 員工 "emp.err@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.err@1111.com.tw" 的 Email 改為 "bad@void.invalid"
    Then 隔離環境回應狀態碼應為 400
    When 超級管理員 "root@1111.com.tw" 以密碼 "Wrong@2026!" 將員工 "emp.err@1111.com.tw" 的 Email 改為 "new.err@1111.com.tw"
    Then 隔離環境回應狀態碼應為 400
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將會員 "db.email@1111.com.tw" 的 Email 改為 "new.db@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-required"

  Scenario: super_admin 成功修改員工 Email：清驗證狀態、作廢舊權杖、撤銷 Session、稽核、通知新舊信箱並更新 LDAP mail
    Given 隔離環境已存在 Active 且已驗證的 LDAP 員工 "old.mail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境員工 "old.mail@1111.com.tw" 已有登入 Session、信任裝置與未用權杖
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "old.mail@1111.com.tw" 的 Email 改為 "new.mail@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 true
    And 隔離環境員工的新 Email "new.mail@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空
    And 隔離環境該員工的舊 Session 與未用權杖應已失效且 SecurityStamp 已輪替
    And 隔離環境 OpenLDAP 中該員工的 mail 應為 "new.mail@1111.com.tw"
    And 隔離環境應有 1 筆 "member.email_change" 稽核紀錄，對象為該員工且不含密碼
    And 隔離環境寄信佇列應同時有給 "old.mail@1111.com.tw" 與 "new.mail@1111.com.tw" 的通知信

  Scenario: 修改員工 Email 撞到未驗證一般帳號時回 409 佔用資訊，帶入 releaseUnverifiedMemberId 可於同交易作廢並完成修改
    Given 隔離環境已存在 Active LDAP 員工 "emp.move@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 隔離環境已存在 Pending 未驗證一般帳號 "unverified.target@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.move@1111.com.tw" 的 Email 改為 "unverified.target@1111.com.tw"
    Then 隔離環境回應狀態碼應為 409
    And 隔離環境錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "emp.move@1111.com.tw" 的 Email 改為 "unverified.target@1111.com.tw" 並作廢佔用者
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境員工的新 Email "unverified.target@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空
    And 隔離環境原佔用者的 Email 應已改為 "@void.invalid" 保留網域

  @isolated
  Scenario: OpenLDAP 故障時修改員工 Email 資料庫仍生效並標示目錄尚未同步
    Given 隔離環境已存在 Active LDAP 員工 "email.503@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 隔離環境停止 OpenLDAP 服務
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "email.503@1111.com.tw" 的 Email 改為 "email.503.new@1111.com.tw"
    Then 隔離環境回應狀態碼應為 200
    And 隔離環境回應的 directorySynced 應為 false
    And 隔離環境員工的新 Email "email.503.new@1111.com.tw" 應已寫入資料庫且 EmailVerifiedAt 為空
