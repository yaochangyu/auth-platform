Feature: 超級管理員未啟用二階段驗證時的 OAuth 授權與換票
  身為平台營運
  我希望超級管理員未啟用二階段驗證前拿不到授權碼與管理 Token
  以便不能繞過會員中心的限制進入管理後台

  # #123；規格 openldap-integration.md §6.1。密碼到期優先（PasswordExpiryAuthorize.feature）。

  Background:
    Given 初始化 Auth Server 測試伺服器
    And 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的角色為 "super_admin"

  Scenario Outline: 授權請求導向二階段驗證設定頁
    When 以 Client "<Client>" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員中心的二階段驗證設定頁
    And 重定向網址不應帶有 Authorization Code
    And 該會員不應有任何授權紀錄

    Examples:
      | Client               |
      | admin-web            |
      | member-web-spa       |
      | demo-third-party-app |

  Scenario: prompt=none 回報須互動
    When 以 Client "member-web-spa" 及合法的 PKCE 參數並帶 prompt=none 發起授權請求
    Then 重定向目標應為該 Client 已登記的 redirect_uri
    And 重定向網址的 error 參數應為 "interaction_required"
    And 重定向網址不應帶有 Authorization Code

  Scenario: 停在同意頁時第二因子被移除，提交同意不發授權碼
    Given 該會員已啟用二階段驗證
    And 會員已登入且已被導向第三方 Client 的同意頁
    And 該會員的第二因子已從資料庫移除
    When 會員勾選範疇 "openid、profile" 並按下同意
    Then 回應狀態碼應為 302
    And 重定向目標應為會員中心的二階段驗證設定頁
    And 該會員不應有任何授權紀錄

  Scenario: 停在同意頁時第二因子被移除，讀取同意頁內容被拒
    Given 該會員已啟用二階段驗證
    And 會員已登入且已被導向第三方 Client 的同意頁
    And 該會員的第二因子已從資料庫移除
    When 前端以該 consent_id 取得同意資訊
    Then 回應狀態碼應為 403
    And 二階段驗證要求應附原授權網址

  Scenario: 啟用二階段驗證後可取得授權碼
    Given 該會員已啟用二階段驗證
    When 以 Client "admin-web" 及合法的 PKCE 參數發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: 取得授權碼後第二因子被移除，admin_api 換票被拒
    Given 該會員已啟用二階段驗證
    And 已以 Client "admin-web" 取得僅含範疇 "openid、admin_api" 的 Authorization Code
    And 該會員的第二因子已從資料庫移除
    When 以 Client "admin-web" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"
    And 回應不應包含 access_token
