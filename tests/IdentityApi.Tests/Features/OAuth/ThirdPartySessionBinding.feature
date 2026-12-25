Feature: 第三方 Token 綁定登入 Session
  身為授權過第三方應用程式的會員
  我希望登出、單一裝置登出或 Session 過期後，第三方拿到的 Token 一併失效
  以便第三方不能持續以我已經登出的身分存取資料

  # ADR 0018、規格 openldap-integration.md §5.10。第三方 = 需同意（Explicit）的 Client。
  # 登出所有裝置、改密碼、重設密碼依會員撤銷第三方 Token 的行為不變（LogoutAllDevices、TokenRevocationAtomicity）。
  # 切換帳號見 SingleBrowserAccount.feature。client_credentials 沒有會員，不受影響（ClientCredentials.feature）。

  Background:
    Given 初始化 Auth Server 測試伺服器
    And 會員同意第三方 Client 的授權並取得 Authorization Code

  Scenario: 第三方的 Access Token 帶有授權當下 Session 的 sid，ID Token 不帶
    When 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 200
    And Access Token 的 sid 應為該會員目前登入的 Session
    And ID Token 不應包含 claim "sid"

  Scenario: Session 有效時第三方可續約並查詢 UserInfo
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And Access Token 的 sid 應為該會員目前登入的 Session
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200

  Scenario Outline: Session 撤銷或過期後，第三方換票被拒
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And <事件>
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"
    And 回應不應包含 access_token

    Examples:
      | 事件                                                             |
      | 會員登出目前的 Session                                             |
      | 會員從另一台裝置的裝置清單登出授權時的 Session                       |
      | 該會員的 Session 已被撤銷                                          |
      | 該會員的 Session 最後活動時間為 14 天又 1 分鐘前                      |
      | 該會員的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前   |

  Scenario Outline: Session 撤銷或過期後，第三方查詢 UserInfo 被拒
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And <事件>
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 401
    And 回應的 WWW-Authenticate 應包含錯誤碼 "invalid_token"

    Examples:
      | 事件                                                             |
      | 會員登出目前的 Session                                             |
      | 會員從另一台裝置的裝置清單登出授權時的 Session                       |
      | 該會員的 Session 最後活動時間為 14 天又 1 分鐘前                      |
      | 該會員的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前   |

  Scenario: 第一方的 Access Token 在 Session 撤銷後也不能查詢 UserInfo
    Given 已以 Client "member-web-spa" 取得僅含範疇 "openid" 的 Access Token
    And 該會員的 Session 已被撤銷
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 401

  Scenario: 取得 Authorization Code 後登出，第三方不能兌換
    Given 會員登出目前的 Session
    When 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"

  Scenario: 登出後第三方的 Access Token 也不能呼叫會員中心 API
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 會員登出目前的 Session
    When 以 Bearer Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 401

  Scenario: 撤銷另一台裝置的 Session 不影響本 Session 授權的第三方
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 該會員另有一台裝置持有另一組有效的 Session Cookie
    And 該會員第二台裝置的 Session 已被撤銷
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200

  Scenario: 登出不刪除同意紀錄，重新登入後不需再次同意
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 會員登出目前的 Session
    And 該會員重新登入
    When 以 Client "demo-third-party-app" 發起相同範疇的授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: 第三方換票視為 Session 活動
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 該會員的 Session 最後活動時間為 10 分鐘前
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 該會員 Session 的最後活動時間應已更新

  Scenario: 換票的活動時間更新沿用 5 分鐘節流
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 該會員的 Session 最後活動時間為 1 分鐘前
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 該會員 Session 的最後活動時間應維持不變

  Scenario: 只靠第三方換票的 Session 可超過 14 天，但最多 30 天
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    And 授權伺服器時間經過 13 天
    And 已以 Refresh Token 續約
    And 授權伺服器時間經過 13 天
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    Given 授權伺服器時間經過 5 天
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"

  Scenario: 第三方剛換過票，會員使用網頁時 Cookie 仍會延長
    Given 該會員重新登入
    And 會員重新授權 Client "demo-third-party-app" 並兌換 Token
    And 授權伺服器時間經過 6 天
    And 該會員的 Session 最後活動時間為 6 天前
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 該會員 Session 的最後活動時間應已更新
    When 會員以目前的 Session Cookie 呼叫會員中心 API
    Then 回應應重發 Session Cookie，到期時間為目前時間加 14 天

  Scenario: native-mobile-app 續約視為 Session 活動
    Given 已以 Client "native-mobile-app" 兌換取得 Token
    And 該會員的 Session 最後活動時間為 10 分鐘前
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 該會員 Session 的最後活動時間應已更新

  Scenario: 升版前簽發、沒有 sid 的 Access Token 到期前仍可查詢 UserInfo
    Given 已持有 Client "demo-third-party-app" 升版前簽發、不含 sid 的 Refresh Token
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200

  Scenario: 管理員授權第三方，第三方仍不能查詢管理員清單
    Given 該會員的角色為 "admin"
    And 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    When 以該 Access Token 查詢管理員清單
    Then 回應狀態碼應為 403

  Scenario Outline: 升版前沒有 sid 的 Refresh Token 被拒，重新授權後恢復
    Given 已持有 Client "<Client>" 升版前簽發、不含 sid 的 Refresh Token
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 欄位應為 "invalid_grant"
    And 回應不應包含 access_token
    When 會員重新授權 Client "<Client>" 並兌換 Token
    Then 回應狀態碼應為 200
    And Access Token 的 sid 應為該會員目前登入的 Session

    Examples:
      | Client               |
      | demo-third-party-app |
      | member-web-spa       |

  Scenario: 第三方 Token 帶 sid 不會因此取得第一方權限
    Given 以 Client "demo-third-party-app" 及正確的 code_verifier 兌換 Token
    When 以 Bearer Access Token 呼叫 GET /api/v1/member/sessions
    Then 回應狀態碼應為 403
    When 以該 Access Token 查詢管理員清單
    Then 回應狀態碼應為 403
