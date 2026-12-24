Feature: 密碼到期時擋新的 OAuth 授權
  身為平台
  我希望密碼到期的會員先改密碼才能授權新的應用程式
  但不影響已取得的 Token 與社群登入

  # 規格：docs/specs/password-policy.md（#113）。

  Background:
    Given 初始化 Auth Server 測試伺服器

  Scenario Outline: 密碼登入的 Session 到期後導向強制變更頁
    Given 會員以密碼登入且持有有效的 Session Cookie
    And 該會員的密碼已於 180 天前設定
    When 以 Client "<Client>" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員中心的密碼到期頁且 returnUrl 為原授權網址
    And 不應建立任何授權紀錄

    Examples:
      | Client           |
      | member-web-spa   |
      | 第三方測試 Client |

  Scenario: prompt=none 回報須互動並指出原因
    Given 會員以密碼登入且持有有效的 Session Cookie
    And 該會員的密碼已於 180 天前設定
    When 以 Client "member-web-spa" 及合法的 PKCE 參數並帶 prompt=none 發起授權請求
    Then 重定向目標應為該 Client 已登記的 redirect_uri
    And 重定向網址的 error 參數應為 "interaction_required"
    And 重定向網址的 error_uri 參數應為 "https://auth.1111.com.tw/errors/password-expired"

  Scenario: 到期前仍可授權
    Given 會員以密碼登入且持有有效的 Session Cookie
    And 該會員的密碼已於 179 天前設定
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: 社群登入的 Session 不受影響
    Given 會員以社群登入且持有有效的 Session Cookie
    And 該會員的密碼已於 200 天前設定
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario Outline: 同意頁在到期後不可讀取或核准
    Given 會員以密碼登入且已取得第三方 Client 的 consent_id
    And 該會員的密碼已於 180 天前設定
    When <操作>
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 不應建立任何授權紀錄

    Examples:
      | 操作             |
      | 讀取該同意頁內容 |
      | 核准該授權       |

  Scenario: 已取得的 Refresh Token 到期後仍可換票
    Given 第三方 Client 已代表會員取得 Refresh Token
    And 該會員的密碼已於 200 天前設定
    When 以該 Refresh Token 換發新的 Token
    Then 回應狀態碼應為 200

  Scenario: 改密碼後可繼續授權
    Given 會員以密碼登入且持有有效的 Session Cookie
    And 該會員的密碼已於 181 天前設定
    And 該會員以目前密碼變更為新密碼
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state
