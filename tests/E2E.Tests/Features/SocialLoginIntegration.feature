Feature: 旅程三：第三方應用程式的授權流程中，會員在登入頁以社群帳號登入
  身為第三方應用程式的開發者
  我希望尚未登入的會員被導到會員登入頁後，可以選擇 Google 社群登入並回到授權流程
  以便會員同意後我能取得 Token 與 email、姓名；提供者由測試內建的假 OIDC 提供者扮演，其餘服務與資料庫皆為真實

  Background:
    Given 初始化 E2E 測試環境，三個服務共用同一個資料庫與同一個時鐘
    And 管理員 "Root" 角色為 admin，已透過授權中心以 admin-web 登入管理後台
    And 開發者 "Alice" 已透過授權中心以 developer-web 登入開發者後台
    And 專案 "Alice-Shop" 已由開發者 "Alice" 申請並通過管理員 "Root" 審核，類型 "Confidential"，回呼網址 "https://shop.example.com/callback"，範疇 "openid、profile、email、offline_access"
    And 開發者 "Alice" 已為專案 "Alice-Shop" 發行 Client Secret

  Scenario: 訪客以 Google 社群登入後同意授權，第三方換票並取得 email 與暱稱
    Given 假提供者的使用者為 sub "g-e2e-1"、email "social-mary@example.com"、email 已驗證、name "社群瑪麗"
    When 第三方後端 "Alice-Shop" 帶 PKCE 參數導向尚未登入的訪客至授權端點，要求範疇 "openid、profile、email"
    Then 授權請求應導向會員登入頁，並帶有回到授權端點的 returnUrl
    When 訪客 "Mary" 在登入頁選擇以 "google" 社群登入，並在提供者端同意
    Then 社群登入應導回授權端點，並已發行 Session Cookie
    When 會員 "Mary" 帶著登入後的 Session 回到授權端點
    Then 授權請求應導向同意頁並帶有 consent_id
    When 會員 "Mary" 同意授權
    Then 應導回第三方的回呼網址並帶有 Authorization Code 與原本的 state
    When 第三方後端 "Alice-Shop" 以 Authorization Code、code_verifier 與正確的 Client Secret 換票
    Then 回應狀態碼應為 200
    And 回應應包含 access_token 與 id_token
    When 第三方後端 "Alice-Shop" 以 Access Token 呼叫 UserInfo
    Then 回應狀態碼應為 200
    And UserInfo 的 email 應為 "social-mary@example.com"
    And UserInfo 的 email_verified 應為 true
    And UserInfo 的 nickname 應為 "社群瑪麗"
    And UserInfo 的 sub 應為會員 "Mary" 的識別碼
