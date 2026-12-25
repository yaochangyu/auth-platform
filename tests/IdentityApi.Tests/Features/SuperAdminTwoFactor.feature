Feature: 超級管理員強制二階段驗證
  身為平台營運
  我希望超級管理員未啟用二階段驗證前不能做任何管理操作，啟用後也不能全部解除
  以便權限最高的帳號不會只靠密碼保護

  # #123；規格 openldap-integration.md §6.1。「已啟用」＝ Authenticator 或 Email 驗證碼任一種。
  # OAuth 授權與換票見 OAuth/SuperAdminTwoFactorAuthorize.feature；admin-api 見 AdminApi.Tests/Features/AdminAccess.feature。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "boss@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "boss@example.com" 的角色為 "super_admin"

  Scenario: 未啟用二階段驗證仍可登入
    When 會員 "boss@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie

  Scenario Outline: 未啟用時，設定二階段驗證所需的端點可用
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    When 以該 Session Cookie 呼叫 "<方法>" "<路徑>"
    Then 回應的錯誤類型不應為 "https://auth.1111.com.tw/errors/two-factor-required"
    And 回應狀態碼應為 <狀態碼>

    # 不帶內容的寫入請求得到 400（參數驗證），代表已通過二階段驗證限制。
    Examples:
      | 方法 | 路徑                                       | 狀態碼 |
      | GET  | /api/v1/member/two-factor                  | 200    |
      | POST | /api/v1/member/two-factor/totp/setup       | 400    |
      | POST | /api/v1/member/two-factor/totp/enable      | 400    |
      | POST | /api/v1/member/two-factor/email-otp/send   | 400    |
      | POST | /api/v1/member/two-factor/email-otp/enable | 400    |
      | GET  | /api/v1/member/password/status             | 200    |
      | PUT  | /api/v1/member/password                    | 400    |
      | GET  | /api/v1/member/profile                     | 200    |
      | POST | /api/v1/auth/logout                        | 200    |

  Scenario Outline: 未啟用時，其他 Cookie 端點一律拒絕
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    When 以該 Session Cookie 呼叫 "<方法>" "<路徑>"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-required"

    Examples:
      | 方法   | 路徑                                   |
      | PATCH  | /api/v1/member/profile                 |
      | PUT    | /api/v1/member/phone                   |
      | POST   | /api/v1/member/email-change            |
      | GET    | /api/v1/member/sessions                |
      | GET    | /api/v1/member/login-attempts          |
      | GET    | /api/v1/member/connected-apps          |
      | GET    | /api/v1/member/social-identities       |
      | POST   | /api/v1/member/password/set-code       |
      | POST   | /api/v1/member/sessions/logout-all     |

  Scenario Outline: 啟用任一種第二因子後不再受限
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "<因子>"
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 200

    Examples:
      | 因子               |
      | 只有 Authenticator |
      | 只有 Email  |

  Scenario Outline: 其他角色未啟用二階段驗證不受限
    Given 會員 "boss@example.com" 的角色為 "<角色>"
    And 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 200

    Examples:
      | 角色     |
      | member   |
      | employee |
      | admin    |

  Scenario: 密碼到期優先於二階段驗證要求
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的密碼已於 180 天前設定
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

  Scenario Outline: 超級管理員不可解除最後一種第二因子
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "<因子>"
    When 會員 "boss@example.com" 以正確密碼與有效的第二因子解除 "<解除>"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-mandatory"
    And 會員 "boss@example.com" 的二階段驗證狀態應為已啟用

    Examples:
      | 因子               | 解除          |
      | 只有 Authenticator | Authenticator |
      | 只有 Email  | Email 驗證碼  |

  # 被拒絕的請求不可消耗第二因子（復原碼用完就只能請部署者改資料庫）。
  Scenario: 超級管理員用復原碼解除唯一的因子被拒絕，不消耗復原碼
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "boss@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼 "關閉 Authenticator"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-mandatory"
    And 會員 "boss@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼

  Scenario Outline: 超級管理員兩種因子都有時可解除其中一種，但不能再解除另一種
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "兩者皆有"
    When 會員 "boss@example.com" 以正確密碼與有效的第二因子解除 "<先解除>"
    Then 回應狀態碼應為 204
    When 會員 "boss@example.com" 以正確密碼與有效的第二因子解除 "<再解除>"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-mandatory"

    Examples:
      | 先解除        | 再解除        |
      | Authenticator | Email 驗證碼  |
      | Email 驗證碼  | Authenticator |

  Scenario: admin 仍可解除最後一種第二因子
    Given 會員 "boss@example.com" 的角色為 "admin"
    And 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "boss@example.com" 以正確密碼與有效的第二因子解除 "Authenticator"
    Then 回應狀態碼應為 204

  # 兩種因子都有時並行各解除一種：兩邊都不能看到「另一種還在」，否則會變成沒有任何第二因子。
  Scenario: 超級管理員同時解除兩種第二因子，只有一個成功
    Given 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的第二因子設定為 "兩者皆有"
    When 會員 "boss@example.com" 的兩種第二因子解除請求同時進行
    Then 兩個解除回應應為一個 204 與一個 409
    And 會員 "boss@example.com" 的二階段驗證狀態應為已啟用

  # ---- 升版後的脫困路徑 ----

  Scenario: 已登入的 admin 升為超級管理員後，在原 Session 啟用二階段驗證即解除限制
    Given 會員 "boss@example.com" 的角色為 "admin"
    And 會員 "boss@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "boss@example.com" 的角色為 "super_admin"
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-required"
    Given 會員 "boss@example.com" 已啟用 Authenticator
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 200

  Scenario: 只用社群登入、沒有密碼的超級管理員，以忘記密碼設定密碼後啟用二階段驗證
    Given 會員 "boss@example.com" 沒有密碼，並以綁定的社群帳號登入
    When 會員 "boss@example.com" 以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-not-set"
    Given 會員 "boss@example.com" 以忘記密碼把密碼重設為 "N3w-P@ssw0rd2026!"
    And 會員 "boss@example.com" 已以密碼 "N3w-P@ssw0rd2026!" 登入並持有 Session Cookie
    When 會員 "boss@example.com" 以密碼 "N3w-P@ssw0rd2026!" 開始綁定 Authenticator
    Then 回應狀態碼應為 200
    When 會員 "boss@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200
    When 以該 Session Cookie 呼叫 "GET" "/api/v1/member/sessions"
    Then 回應狀態碼應為 200
