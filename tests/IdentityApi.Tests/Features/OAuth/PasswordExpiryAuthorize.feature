Feature: 密碼到期時擋新的 OAuth 授權
  身為平台
  我希望密碼到期的會員先改密碼才能授權新的應用程式
  但不影響已取得的 Token 與社群登入

  # 規格：docs/specs/password-policy.md（#113）。會員以真實登入取得 Session（密碼、二階段驗證、信任裝置）。

  Background:
    Given 初始化 Auth Server 測試伺服器

  Scenario Outline: 密碼系登入的 Session 到期後導向強制變更頁
    Given 授權會員以 "<登入方式>" 登入
    And 授權會員的密碼已於 180 天前設定
    When 授權會員向 "<Client>" 發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為密碼到期頁且 returnUrl 為原授權網址
    And 授權會員不應有任何授權紀錄

    Examples:
      | 登入方式     | Client               |
      | 密碼         | member-web-spa       |
      | 密碼         | demo-third-party-app |
      | 密碼加 TOTP  | member-web-spa       |
      | 信任裝置     | member-web-spa       |

  Scenario: prompt=none 回報須互動並指出原因
    Given 授權會員以 "密碼" 登入
    And 授權會員的密碼已於 180 天前設定
    When 授權會員向 "member-web-spa" 以 prompt=none 發起授權請求
    Then 重定向目標應為該 Client 已登記的 redirect_uri
    And 重定向網址的 error 參數應為 "interaction_required"
    And 重定向網址應帶回原 state、error_uri 為密碼到期且沒有授權碼

  Scenario: 到期前仍可授權
    Given 授權會員以 "密碼" 登入
    And 授權會員的密碼已於 179 天前設定
    When 授權會員向 "member-web-spa" 發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: 社群登入的 Session 不受影響
    Given 授權會員以 "密碼" 登入
    And 授權會員的 Session 改為社群登入建立
    And 授權會員的密碼已於 200 天前設定
    When 授權會員向 "member-web-spa" 發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: 已有永久授權的第三方也不再發授權碼
    Given 授權會員以 "密碼" 登入
    And 授權會員已同意第三方應用程式
    And 授權會員的密碼已於 180 天前設定
    When 授權會員向 "demo-third-party-app" 發起授權請求
    Then 重定向目標應為密碼到期頁且 returnUrl 為原授權網址

  Scenario: 到期後讀取同意頁回 403 並附原授權網址
    Given 授權會員以 "密碼" 登入
    And 授權會員已被導向第三方同意頁
    And 授權會員的密碼已於 180 天前設定
    When 授權會員讀取同意頁內容
    Then 回應狀態碼應為 403
    And 授權端錯誤類型應為密碼到期且附原授權網址

  Scenario: 到期後核准同意改導向強制變更頁
    Given 授權會員以 "密碼" 登入
    And 授權會員已被導向第三方同意頁
    And 授權會員的密碼已於 180 天前設定
    When 授權會員按下 "approve"
    Then 回應狀態碼應為 302
    And 重定向目標應為密碼到期頁且 returnUrl 為原授權網址
    And 授權會員不應有任何授權紀錄

  Scenario: 到期後仍可拒絕授權
    Given 授權會員以 "密碼" 登入
    And 授權會員已被導向第三方同意頁
    And 授權會員的密碼已於 180 天前設定
    When 授權會員按下 "deny"
    Then 回應狀態碼應為 302
    And 授權端應導回 Client 且 error 為 "access_denied"

  Scenario: 已取得的 Refresh Token 到期後仍可換票
    Given 授權會員以 "密碼" 登入
    And 授權會員已取得第三方 Refresh Token
    And 授權會員的密碼已於 200 天前設定
    When 授權會員的第三方以 Refresh Token 換發 Token
    Then 回應狀態碼應為 200

  Scenario: 改密碼後可繼續授權
    Given 授權會員以 "密碼" 登入
    And 授權會員的密碼已於 181 天前設定
    And 授權會員以目前密碼變更為新密碼
    When 授權會員向 "member-web-spa" 發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state
