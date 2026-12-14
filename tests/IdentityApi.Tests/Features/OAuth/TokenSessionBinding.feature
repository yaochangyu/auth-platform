Feature: 第一方 Token 綁定登入 Session
  身為在多台裝置登入的會員
  我希望第一方 App 與網頁取得的 Token 綁定登入時的 Session
  以便單機登出、登出所有裝置後，該裝置的 Token 不能再被續約，第三方授權則不受影響

  # 第一方 = 免同意（Implicit）的 Client。Session 由 identity-api 擁有，auth-server 不建立也不寫入。
  # 第一方 Token 的 sid 沿用授權時 Cookie 內的 Session 識別碼；Session 的有效條件與 Cookie 驗證相同（未撤銷、閒置未滿 14 天、建立未滿 30 天）。
  # sid 只放進 Access Token，Refresh Token 與 Authorization Code 內部保存同一個 sid，ID Token 不含 sid。
  # 部署前核發、沒有 sid 的 Refresh Token 與第三方 Token 無法區分，一律放行；UserInfo 不檢查 Session（Access Token 最長 15 分鐘）。

  Background:
    Given 初始化 Auth Server 測試伺服器

  Scenario Outline: 第一方 Client 取得的 Access Token 帶有登入 Session 的 sid
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "<Client>" 取得 Authorization Code
    When 以 Client "<Client>" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 200
    And Access Token 的 sid 應為該會員目前登入的 Session
    And ID Token 不應包含 claim "sid"

    Examples:
      | Client            |
      | member-web-spa    |
      | native-mobile-app |

  Scenario: 第三方 Client 取得的 Access Token 不帶 sid
    Given 會員同意第三方 Client 的授權並取得 Authorization Code
    When 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 200
    And Access Token 不應包含 claim "sid"

  Scenario: Session 仍有效時 Refresh Token 續約成功且新 Access Token 仍帶同一個 sid
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 兌換取得 Token
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And Access Token 的 sid 應為該會員目前登入的 Session

  Scenario Outline: 取得 Authorization Code 後 Session 失效，不能兌換 Token
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 取得 Authorization Code
    And <Session 狀態>
    When 以 Client "member-web-spa" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"
    And 回應不應包含 access_token

    Examples:
      | Session 狀態                                                     |
      | 該會員的 Session 已被撤銷                                          |
      | 該會員的 Session 最後活動時間為 14 天又 1 分鐘前                      |
      | 該會員的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前   |

  Scenario Outline: Session 失效後，該裝置的 Refresh Token 不能續約
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "native-mobile-app" 兌換取得 Token
    And <Session 狀態>
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"
    And 回應不應包含 access_token

    Examples:
      | Session 狀態                                                     |
      | 該會員的 Session 已被撤銷                                          |
      | 該會員的 Session 最後活動時間為 14 天又 1 分鐘前                      |
      | 該會員的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前   |

  Scenario: 輪替後取得的新 Refresh Token 仍綁定同一個 Session
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 兌換取得 Token
    And 已以 Refresh Token 續約
    And 該會員的 Session 已被撤銷
    When 使用輪替後取得的新 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"

  Scenario: 同一會員撤銷第一台裝置的 Session，不影響第二台裝置的 Refresh Token
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員另有一台裝置持有另一組有效的 Session Cookie
    And 會員改用另一台裝置的 Session Cookie
    And 已以 Client "member-web-spa" 兌換取得 Token
    And 該會員第一台裝置的 Session 已被撤銷
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 回應應包含新的 Access Token

  Scenario: 同一會員撤銷第二台裝置的 Session，第二台的 Refresh Token 不能續約，即使第一台仍有效
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員另有一台裝置持有另一組有效的 Session Cookie
    And 會員改用另一台裝置的 Session Cookie
    And 已以 Client "member-web-spa" 兌換取得 Token
    And 該會員第二台裝置的 Session 已被撤銷
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"

  Scenario: 不核發 Refresh Token 的第一方 Client（開發者後台）的 Access Token 也帶 sid
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "developer-web" 取得僅含範疇 "openid、profile、developer_api" 的 Access Token
    Then Access Token 的 sid 應為該會員目前登入的 Session

  Scenario: 第三方 Client 的 Refresh Token 不受登入 Session 撤銷影響
    Given 會員同意第三方 Client 的授權並取得 Authorization Code
    And 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 回應應包含 Refresh Token
    And 該會員的 Session 已被撤銷
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 回應應包含新的 Access Token
