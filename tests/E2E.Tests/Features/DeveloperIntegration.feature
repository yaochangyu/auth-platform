Feature: 旅程一：開發者申請串接會員登入
  身為第三方應用程式的開發者
  我希望在開發者後台送出申請、通過管理員審核，並設定好回呼網址、範疇與 Secret
  以便我的應用程式能讓會員用統一帳號登入；整段流程由真實的 developer-api、admin-api、identity-api 與同一個資料庫串起

  Background:
    Given 初始化 E2E 測試環境，三個服務共用同一個資料庫與同一個時鐘
    And 管理員 "Root" 角色為 admin，已透過授權中心以 admin-web 登入管理後台
    And 開發者 "Alice" 已透過授權中心以 developer-web 登入開發者後台
    And 會員 "Mary" 已註冊並登入會員中心

  Scenario: 送件後在審核通過前，授權與發行 Secret 都不被放行
    When 開發者 "Alice" 送出申請單建立專案 "Alice-Shop"，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email"
    Then 回應狀態碼應為 201
    And 專案 "Alice-Shop" 的狀態應為 "PendingReview"
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 400
    And 回應不應包含 Location 標頭
    When 開發者 "Alice" 為專案 "Alice-Shop" 發行 Client Secret
    Then 回應狀態碼應為 409
    When 開發者 "Alice" 修改專案 "Alice-Shop" 的 OAuth 設定
    Then 回應狀態碼應為 409

  Scenario: 審核通過並發行 Secret 後，第三方後端才能完成授權碼換票
    Given 專案 "Alice-Shop" 已由開發者 "Alice" 申請，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email"
    When 管理員 "Root" 核准專案 "Alice-Shop"
    Then 回應狀態碼應為 200
    And 專案 "Alice-Shop" 的狀態應為 "Active"
    And 開發者 "Alice" 應收到專案 "Alice-Shop" 的核准通知信
    When 會員 "Mary" 申請忘記密碼
    Then 會員 "Mary" 收到的重設密碼信應使用系統預設寄件者名稱
    When 開發者 "Alice" 為專案 "Alice-Shop" 發行 Client Secret
    Then 回應狀態碼應為 201
    And 回應應包含一次性顯示的 Secret 明文
    And 資料庫中專案 "Alice-Shop" 的 Secret 只存雜湊
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 及合法的 PKCE 參數發起授權請求
    Then 授權請求應導向同意頁並帶有 consent_id
    When 會員 "Mary" 同意授權
    And 第三方後端 "Alice-Shop" 以 Authorization Code、code_verifier 與發行的 Client Secret 換票
    Then 回應狀態碼應為 200
    And 回應應包含 access_token

  Scenario: 申請被退件後修改並重新送審，通過後才能串接
    Given 專案 "Alice-Shop" 已由開發者 "Alice" 申請，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email"
    When 管理員 "Root" 退件專案 "Alice-Shop"，原因 "官網網址無法開啟"
    Then 專案 "Alice-Shop" 的狀態應為 "Rejected"
    And 開發者 "Alice" 應收到專案 "Alice-Shop" 的退件通知信，內含原因 "官網網址無法開啟"
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 400
    And 回應不應包含 Location 標頭
    When 管理員 "Root" 直接核准已退件的專案 "Alice-Shop"
    Then 回應狀態碼應為 409
    When 開發者 "Alice" 以完整申請單（官網改為 "https://shop.example.com"）重新送審專案 "Alice-Shop"
    Then 專案 "Alice-Shop" 的狀態應為 "PendingReview"
    When 時間經過 1 小時
    And 管理員 "Root" 核准專案 "Alice-Shop"
    Then 開發者 "Alice" 應收到專案 "Alice-Shop" 的核准通知信
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 及合法的 PKCE 參數發起授權請求
    Then 授權請求應導向同意頁並帶有 consent_id

  Scenario: 核准後調整回呼網址與範疇，會同步到授權中心且舊設定立即失效
    Given 專案 "Alice-Shop" 已由開發者 "Alice" 申請並通過管理員 "Root" 審核，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email"
    When 開發者 "Alice" 設定專案 "Alice-Shop" 的 OAuth Client：類型 "Confidential"，回呼網址 "https://staging.shop.example.com/callback"，範疇 "openid、email"
    Then 回應狀態碼應為 200
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 帶回呼網址 "https://staging.shop.example.com/callback" 並要求範疇 "openid、email" 發起授權請求
    Then 授權請求應導向同意頁並帶有 consent_id
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 帶回呼網址 "https://shop.example.com/callback" 並要求範疇 "openid、email" 發起授權請求
    Then 回應狀態碼應為 400
    And 回應不應包含 Location 標頭
    When 會員 "Mary" 以專案 "Alice-Shop" 的 Client 帶回呼網址 "https://staging.shop.example.com/callback" 並要求範疇 "openid、email、profile" 發起授權請求
    Then 回應狀態碼應為 400
    And 回應不應包含 Location 標頭

  Scenario: Public Client 不能發行 Secret，仍能以 PKCE 不帶 Secret 完成換票
    Given 專案 "Alice-App" 已由開發者 "Alice" 申請並通過管理員 "Root" 審核，類型 "Public"，回呼網址 "https://app.example.com/callback"，範疇 "openid、profile、email"
    When 開發者 "Alice" 為專案 "Alice-App" 發行 Client Secret
    Then 回應狀態碼應為 409
    When 會員 "Mary" 以專案 "Alice-App" 的 Client 及合法的 PKCE 參數發起授權請求
    Then 授權請求應導向同意頁並帶有 consent_id
    When 會員 "Mary" 同意授權
    And 第三方後端 "Alice-App" 以 Authorization Code 與 code_verifier 換票，不帶 Client Secret
    Then 回應狀態碼應為 200
    And 回應應包含 access_token

  Scenario: 其他開發者無法管理我的專案
    Given 專案 "Alice-Shop" 已由開發者 "Alice" 申請並通過管理員 "Root" 審核，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid"
    And 開發者 "Bob" 已透過授權中心以 developer-web 登入開發者後台
    When 開發者 "Bob" 設定專案 "Alice-Shop" 的 OAuth Client：類型 "Confidential"，回呼網址 "https://bob.example.com/callback"，範疇 "openid"
    Then 回應狀態碼應為 404
    When 開發者 "Bob" 為專案 "Alice-Shop" 發行 Client Secret
    Then 回應狀態碼應為 404
    When 開發者 "Alice" 取得專案 "Alice-Shop" 的 OAuth 設定
    Then 回應的 Redirect URIs 應為 "https://shop.example.com/callback"
    And 回應的 Secret 清單應有 0 組
