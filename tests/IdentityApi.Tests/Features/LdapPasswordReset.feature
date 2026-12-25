@ldap @identity
Feature: LDAP 員工密碼到期自助重設流程
  身為密碼已超過 180 天到期的內部員工
  我希望透過忘記密碼信箱驗證連結自助重設密碼
  以便在無需管理員介入的情況下恢復帳號存取，同時維持防探測與安全邊界

  # 規格：docs/specs/openldap-integration.md §5.6、§8；issue #125。

  Background:
    Given 初始化整合測試伺服器與自建 OpenLDAP

  Scenario: 到期員工（含 Email 未驗證者）申請忘記密碼時收到重設權杖
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "expired-emp@1111.com.tw"，資料庫鏡像 password_changed_at 為 181 天前
    When 使用者以 Email "expired-emp@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 系統應為該員工寫入一筆尚未使用的重設密碼驗證權杖
    And 系統應為該員工派發重設密碼驗證信

  Scenario: 未到期員工申請忘記密碼時回應一致，但不發權杖只寄洽管理員通知
    Given 已存在一名 Active 的 LDAP 員工 "active-emp@1111.com.tw"，資料庫鏡像 password_changed_at 為 10 天前
    When 分別以 "active-emp@1111.com.tw" 與未註冊的 "unknown-emp@1111.com.tw" 呼叫忘記密碼 API
    Then 兩者回應狀態碼皆應為 200 且回應內容完全相同
    And 系統不應為 "active-emp@1111.com.tw" 寫入重設密碼驗證權杖
    And 系統應寄給 "active-emp@1111.com.tw" 內容為「請洽管理員重設」的通知信

  Scenario: OpenLDAP 故障時申請忘記密碼不連 LDAP、不回 503，回應與正常時一致
    Given 已存在一名 Active 的 LDAP 員工 "forgot-down@1111.com.tw"，資料庫鏡像 password_changed_at 為 181 天前
    When OpenLDAP 服務停止（無法連線）
    And 使用者以 Email "forgot-down@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 回應內容與正常帳號申請時完全相同

  Scenario: 到期員工持重設權杖重設密碼成功，清除退避並標記 Email 已驗證
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "reset-ok@1111.com.tw"，LDAP 密碼於 181 天前設定且 pwdReset 非 TRUE
    And 該員工已有登入失敗停用與舊 Session
    And 該員工已透過忘記密碼取得重設權杖 "emp-reset-token"
    When 使用者攜帶 "emp-reset-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
    And LDAP 中該員工的 pwdReset 應非 TRUE
    And 該員工資料庫的 EmailVerifiedAt 應已寫入，且密碼登入停用與退避已解除
    And 該員工的舊 Session 應已失效
    And 該員工以新密碼 "ResetLd@p2026!" 登入應回應 200

  Scenario: 申請權杖後若已被管理員重設（pwdReset=TRUE）或未到期，自助重設視同權杖無效
    Given 已存在一名 Active 的 LDAP 員工 "reset-conflict@1111.com.tw"，LDAP 密碼於 181 天前設定
    And 該員工已透過忘記密碼取得重設權杖 "stale-emp-token"
    When 管理員已重設該員工的 LDAP 密碼使 pwdReset 為 TRUE
    And 使用者攜帶 "stale-emp-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410

  Scenario: OpenLDAP 故障時持重設權杖重設密碼回 503 且權杖不核銷
    Given 已存在一名 Active 的 LDAP 員工 "reset-503@1111.com.tw"，LDAP 密碼於 181 天前設定
    And 該員工已透過忘記密碼取得重設權杖 "keep-emp-token"
    When OpenLDAP 服務停止（無法連線）
    And 使用者攜帶 "keep-emp-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    When OpenLDAP 服務恢復正常
    And 使用者再次攜帶 "keep-emp-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
