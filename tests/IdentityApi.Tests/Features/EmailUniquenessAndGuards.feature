@ldap @identity
Feature: Email 全域唯一、資料庫遷移檢查、舊流程防護、員工 Email 驗證與健康檢查
  身為平台架構與資安維護者
  我希望 Email 不分大小寫全域唯一、舊流程不能替員工帳號開出第二條登入路徑
  並且員工能驗證公司信箱、維運人員能透過健康檢查觀測 OpenLDAP 狀態

  # 規格：docs/specs/openldap-integration.md §2.1、§3、§5.9、§5.11、§10.1；issue #125。

  Background:
    Given 初始化整合測試伺服器與自建 OpenLDAP

  # --- 升版前檢查與資料庫遷移（#125 AC / §3 / §10.1） ---

  @isolated
  Scenario: 升版前若存在僅大小寫不同的重複 Email，Migration 失敗並指出原因且資料結構不變
    Given 一個尚未套用 #125 Migration 的資料庫中存在 "Twin@1111.com.tw" 與 "twin@1111.com.tw" 兩筆會員
    When 執行 #125 資料庫 Migration
    Then Migration 應失敗並指出存在重複的 Email
    And 資料表結構與既有會員資料應維持不變

  @isolated
  Scenario: 無重複 Email 時 Migration 成功，既有會員為 database 且資料庫層強制唯一與 check constraint
    Given 一個尚未套用 #125 Migration 的資料庫中沒有重複 Email，且已有一筆會員 "Clean@1111.com.tw"
    When 執行 #125 資料庫 Migration
    Then Migration 應成功，既有會員的 auth_source 應為 "database"
    And 直接寫入僅大小寫不同的 Email "clean@1111.com.tw" 應被資料庫唯一索引拒絕
    And 直接寫入 auth_source 為 "ldap" 但帶有 password_hash 的資料列應被 check constraint 拒絕
    And 直接寫入 role 為 "super_admin" 但 auth_source 為 "ldap" 的資料列應被 check constraint 拒絕

  # --- Email 不分大小寫全域唯一 ---

  Scenario Outline: 以不同大小寫註冊已存在的一般帳號或員工帳號皆回 200 且回應一致（不洩漏帳號是否存在或類型）
    Given 已存在一名 <帳號描述>，Email 為 "<已存在 Email>"
    When 使用者以 Email "<註冊 Email>" 密碼 "P@ssw0rd2026!" 呼叫註冊 API
    Then 回應狀態碼應為 200
    And 回應的註冊結果與一般已啟用帳號衝突時一致

    Examples:
      | 帳號描述                 | 已存在 Email          | 註冊 Email            |
      | Active 的一般資料庫會員  | dup-db@1111.com.tw    | DUP-DB@1111.com.tw    |
      | Email 未驗證的 LDAP 員工 | dup-emp@1111.com.tw   | Dup-Emp@1111.com.tw   |
      | Email 已驗證的 LDAP 員工 | dup-emp-v@1111.com.tw | DUP-EMP-V@1111.com.tw |

  Scenario: 以不同大小寫重新註冊 Pending 會員時視為同一筆重寄驗證信，不可發生 500
    Given 系統已存在一筆 Email 為 "Pend-Case@1111.com.tw" 且狀態為 Pending 的會員
    When 使用者以 Email "pend-case@1111.com.tw" 密碼 "P@ssw0rd2026!" 呼叫註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中 "Pend-Case@1111.com.tw" 應收到新的驗證信，且會員數仍為 1

  Scenario Outline: 變更 Email 時新 Email 與既有會員或員工僅大小寫不同皆回 409
    Given 已存在一名 Active 的一般資料庫會員 "changer@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 已存在一名 <目標描述>，Email 為 "<目標 Email>"
    And 會員 "changer@1111.com.tw" 已登入並持有 Session Cookie
    When 該會員申請變更 Email 為 "<申請 Email>" 且密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-in-use"

    Examples:
      | 目標描述       | 目標 Email               | 申請 Email               |
      | 一般資料庫會員 | Other-User@1111.com.tw   | other-user@1111.com.tw   |
      | LDAP 員工      | Staff-Target@1111.com.tw | staff-target@1111.com.tw |

  Scenario: 變更 Email 時若只改大小寫應回 400
    Given 已存在一名 Active 的一般資料庫會員 "case-self@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "case-self@1111.com.tw" 已登入並持有 Session Cookie
    When 該會員申請變更 Email 為 "CASE-SELF@1111.COM.TW" 且密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 400

  # --- 舊流程防護（社群登入、設定密碼、變更 Email、初始設定） ---

  Scenario Outline: 員工 Email 走社群登入時，即使雙方都已驗證也絕不自動綁定、不建帳號
    Given 已存在一名 <員工驗證狀態> 的 LDAP 員工，Email 為 "sso-emp@1111.com.tw"
    And 假提供者的使用者為 sub "ext-emp-1"、email "SSO-EMP@1111.com.tw"、email 已驗證
    When 瀏覽器以 "<提供者>" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=<提供者>"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "ext-emp-1" 的社群身分
    And 資料庫中 Email 為 "sso-emp@1111.com.tw" 的會員應只有 1 位

    Examples:
      | 提供者    | 員工驗證狀態 |
      | google    | Email 已驗證 |
      | google    | Email 未驗證 |
      | microsoft | Email 已驗證 |

  Scenario: 社群登入補填 Email 時填寫員工 Email 回 202 並寄出已有帳號通知信，不洩漏帳號存在
    Given 已存在一名 Active 的 LDAP 員工 "sso-complete@1111.com.tw"
    And 使用者以未提供 Email 的社群帳號登入並取得補填票證
    When 使用者以該票證與 Email "SSO-Complete@1111.com.tw" 呼叫 POST /api/v1/auth/external/complete
    Then 回應狀態碼應為 202
    And 不應寄出任何驗證碼信到 "sso-complete@1111.com.tw"
    And 資料庫中應有 1 封寄給 "sso-complete@1111.com.tw" 的已有帳號通知信

  Scenario: 員工帳號在會員中心發起綁定社群帳號被拒回 403，且查詢社群清單顯示 hasPassword 為 true
    Given 已存在一名 Active 的 LDAP 員工 "emp-link@1111.com.tw"
    And 該員工已登入並持有 Session Cookie
    When 該員工呼叫 GET /api/v1/member/social-identities
    Then 回應狀態碼應為 200
    And 回應內容的 hasPassword 應為 true
    When 該員工呼叫 GET /api/v1/member/social-identities/google/link
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"

  Scenario: 員工帳號不可透過設定密碼端點設定資料庫密碼
    Given 已存在一名 Active 的 LDAP 員工 "emp-setpwd@1111.com.tw"
    And 該員工已登入並持有 Session Cookie
    When 該員工呼叫 POST /api/v1/member/password/set-code
    Then 回應狀態碼應為 409
    And 系統不應寄出設定密碼驗證碼
    When 該員工攜帶有效格式驗證碼 "123456" 與合規密碼 "NewDb@2026!" 呼叫 POST /api/v1/member/password/set
    Then 回應狀態碼應為 409
    And 該員工資料庫的 password_hash 應仍為 null

  Scenario: 員工帳號（含 LDAP 來源的 admin）不可自行變更 Email
    Given 已存在一名角色為 "admin" 的 LDAP 員工 "emp-admin@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie
    When 該員工申請變更 Email 為 "new-personal@1111.com.tw" 且密碼為 "Ld@pPass2026!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"

  Scenario: 初始設定超級管理員拒絕將 LDAP 員工帳號升級為 super_admin
    Given 資料庫尚無 super_admin 且已產生啟動權杖
    And 已存在一名 Active 的 LDAP 員工 "emp-bootstrap@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 使用者以啟動權杖、Email "emp-bootstrap@1111.com.tw" 與密碼 "Ld@pPass2026!" 呼叫 POST /api/v1/setup/admin
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"
    And 該員工的角色應仍為 "employee"，資料庫中不應有 "super_admin"，且失敗次數不應增加

  # --- 員工 Email 驗證 ---

  Scenario: 未驗證 Email 的員工可寄送驗證信並完成驗證，狀態維持 Active 且有 60 秒冷卻
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "emp-verify@1111.com.tw"
    And 該員工已登入並持有 Session Cookie
    When 該員工呼叫 POST /api/v1/member/email/verification
    Then 回應狀態碼應為 204
    And 系統應為該員工寫入一筆用途為 "EmployeeEmailVerification" 的驗證權杖 "emp-email-tok"
    When 該員工於 10 秒後再次呼叫 POST /api/v1/member/email/verification
    Then 回應狀態碼應為 429
    When 使用者攜帶 "emp-email-tok" 呼叫 POST /api/v1/auth/verify-email
    Then 回應狀態碼應為 200
    And 該員工資料庫的 EmailVerifiedAt 應已寫入且狀態仍為 "Active"
    When 該員工於 61 秒後再次呼叫 POST /api/v1/member/email/verification
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-verified"

  Scenario: 員工不可拿密碼變更的 changeToken 冒充 Email 驗證權杖
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "emp-fake-tok@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該員工以臨時密碼登入並取得 changeToken
    When 使用者攜帶該 changeToken 呼叫 POST /api/v1/auth/verify-email
    Then 回應狀態碼應為 404
    And 該員工資料庫的 EmailVerifiedAt 應仍為 null
    And 該 changeToken 應尚未核銷且仍可用於到期密碼變更

  Scenario: 一般資料庫會員不可呼叫員工 Email 驗證寄信端點
    Given 已存在一名 Active 的一般資料庫會員 "db-verify@1111.com.tw"
    And 該會員已登入並持有 Session Cookie
    When 該會員呼叫 POST /api/v1/member/email/verification
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-required"

  # --- /health 健康檢查 ---

  Scenario: PostgreSQL 與 OpenLDAP 皆正常時，健康檢查回傳 Healthy
    When 使用者呼叫 GET /health 端點
    Then 回應狀態碼應為 200
    And 回應內容的 status 欄位應為 "Healthy"
    And 回應內容的 checks 應包含名稱為 "PostgreSQL" 且 status 為 "Healthy" 的檢測項目
    And 回應內容的 checks 應包含名稱為 "OpenLDAP" 且 status 為 "Healthy" 的檢測項目

  @isolated
  Scenario: OpenLDAP 異常時，健康檢查回傳 HTTP 200 與 Degraded 狀態
    When OpenLDAP 服務停止（無法連線）
    And 使用者呼叫 GET /health 端點
    Then 回應狀態碼應為 200
    And 回應內容的 status 欄位應為 "Degraded"
    And 回應內容的 checks 應包含名稱為 "PostgreSQL" 且 status 為 "Healthy" 的檢測項目
    And 回應內容的 checks 應包含名稱為 "OpenLDAP" 且 status 為 "Unhealthy" 的檢測項目
