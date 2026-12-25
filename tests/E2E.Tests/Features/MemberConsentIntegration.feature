Feature: 旅程二：開發者環境真實串接，會員同意提供 email 與姓名
  身為第三方應用程式的開發者
  我希望我的後端以 Authorization Code + PKCE 讓會員登入，並在會員同意後取得 email 與姓名（nickname）
  以便在我的網站顯示會員身分；第三方由測試扮演，以真實的 HTTP 呼叫授權中心，其餘服務與資料庫皆為真實

  Background:
    Given 初始化 E2E 測試環境，三個服務共用同一個資料庫與同一個時鐘
    And 管理員 "Root" 角色為 admin，已透過授權中心以 admin-web 登入管理後台
    And 開發者 "Alice" 已透過授權中心以 developer-web 登入開發者後台
    And 專案 "Alice-Shop" 已由開發者 "Alice" 申請並通過管理員 "Root" 審核，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email、offline_access"
    And 開發者 "Alice" 已為專案 "Alice-Shop" 發行 Client Secret
    And 會員 "Mary" 已註冊、完成 Email 驗證並登入會員中心，Email 為 "mary@example.com"，暱稱為 "瑪麗"

  Scenario: 會員同意 email 與 nickname 後，第三方後端換票並取得會員資料
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    Then 授權請求應導向同意頁並帶有 consent_id
    When 會員 "Mary" 在同意頁看到應用程式名稱 "Alice-Shop" 與範疇 "openid、profile、email"
    And 會員 "Mary" 同意授權
    Then 應導回第三方的回呼網址並帶有 Authorization Code 與原本的 state
    When 第三方後端 "Alice-Shop" 以 Authorization Code、code_verifier 與正確的 Client Secret 換票
    Then 回應狀態碼應為 200
    And 回應應包含 access_token 與 id_token
    When 第三方後端 "Alice-Shop" 以 Access Token 呼叫 UserInfo
    Then 回應狀態碼應為 200
    And UserInfo 的 email 應為 "mary@example.com"
    And UserInfo 的 email_verified 應為 true
    And UserInfo 的 nickname 應為 "瑪麗"
    And UserInfo 的 sub 應為會員 "Mary" 的識別碼

  Scenario: 會員只同意 email，第三方取得的資料不含 nickname
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    And 會員 "Mary" 在同意頁只勾選範疇 "openid、email" 並同意授權
    And 第三方後端 "Alice-Shop" 以 Authorization Code、code_verifier 與正確的 Client Secret 換票
    Then 回應的授權範疇應包含 "openid、email" 且不含 "profile"
    When 第三方後端 "Alice-Shop" 以 Access Token 呼叫 UserInfo
    Then UserInfo 應只包含欄位 "sub、account_type、email、email_verified"

  Scenario: 會員拒絕同意，第三方只收到 access_denied
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    And 會員 "Mary" 拒絕授權
    Then 應導回第三方的回呼網址並帶有 error "access_denied" 與原本的 state
    And 重定向網址不應帶有 Authorization Code
    When 會員 "Mary" 查詢會員中心的已連結應用程式清單
    Then 清單不應包含 "Alice-Shop"

  Scenario: 同意過的會員再次登入同一個第三方時不再詢問
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email"
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    Then 應導回第三方的回呼網址並帶有 Authorization Code 與原本的 state
    And 重定向網址不應帶有 consent_id

  Scenario: 第三方要求比先前同意更多的範疇時，會員需要重新同意
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、email"
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    Then 授權請求應導向同意頁並帶有 consent_id

  Scenario: 第三方以錯誤的 Client Secret 換票時被拒絕
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email"
    When 第三方後端 "Alice-Shop" 取得新的 Authorization Code
    And 第三方後端 "Alice-Shop" 以 Authorization Code、code_verifier 與錯誤的 Client Secret 換票
    Then 回應狀態碼應為 401
    And 回應的 error 應為 "invalid_client"
    And 回應不應包含 access_token

  Scenario: 會員撤銷授權後，第三方的 Token 立即失效
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email、offline_access" 並取得 Token
    When 會員 "Mary" 在會員中心撤銷專案 "Alice-Shop" 的授權
    Then 回應狀態碼應為 204
    When 第三方後端 "Alice-Shop" 以 Access Token 呼叫 UserInfo
    Then 回應狀態碼應為 401
    When 第三方後端 "Alice-Shop" 以 Refresh Token 續約
    Then 回應狀態碼應為 400
    And 回應的 error 應為 "invalid_grant"
    And 回應不應包含 access_token

  Scenario: Secret 輪替過渡期內新舊 Secret 都能換票，作廢舊的之後立即失效
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email"
    When 開發者 "Alice" 為專案 "Alice-Shop" 輪替發行第二組 Client Secret
    Then 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第一組 Secret 換票應回 200
    And 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第二組 Secret 換票應回 200
    When 開發者 "Alice" 作廢專案 "Alice-Shop" 的第一組 Secret
    Then 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第一組 Secret 換票應回 401
    And 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第二組 Secret 換票應回 200

  Scenario: 過渡期 24 小時結束後，舊 Secret 自動失效
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email"
    And 開發者 "Alice" 為專案 "Alice-Shop" 輪替發行第二組 Client Secret
    When 時間經過 25 小時
    Then 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第一組 Secret 換票應回 401
    And 第三方後端 "Alice-Shop" 重新取得 Authorization Code 後以第二組 Secret 換票應回 200

  Scenario: 管理員停權專案後，既有 Token 與新的授權都被拒絕；取消停權也不會復原舊授權
    Given 會員 "Mary" 已同意專案 "Alice-Shop" 取得範疇 "openid、profile、email、offline_access" 並取得 Token
    When 管理員 "Root" 停權專案 "Alice-Shop"，原因 "涉嫌濫用"
    Then 第三方後端 "Alice-Shop" 以先前的 Access Token 呼叫 UserInfo 應回 401
    And 第三方後端 "Alice-Shop" 以先前的 Refresh Token 續約應回 400 且不含 access_token
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    Then 回應狀態碼應為 400
    And 回應不應包含 Location 標頭
    When 管理員 "Root" 取消停權專案 "Alice-Shop"
    And 第三方後端 "Alice-Shop" 帶 PKCE 參數導向會員 "Mary" 至授權端點，要求範疇 "openid、profile、email"
    Then 授權請求應導向同意頁並帶有 consent_id
    And 第三方後端 "Alice-Shop" 以先前的 Refresh Token 續約應回 400 且不含 access_token
