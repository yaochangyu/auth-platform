Feature: 管理後台只接受管理員的 Access Token
  身為平台營運
  我希望一般會員即使走完 admin-web 的授權流程，也不能呼叫管理後台 API
  以便審核權限只屬於角色為 admin 的會員

  Background:
    Given 初始化 E2E 測試環境，三個服務共用同一個資料庫與同一個時鐘
    And 會員 "Mary" 已註冊並登入會員中心，角色為 member

  Scenario: 一般會員以 admin-web 換得的 Access Token 呼叫管理員審核清單被拒絕
    When 會員 "Mary" 以 admin-web 走完授權碼流程並換票
    Then 回應狀態碼應為 200
    When 以該 Access Token 呼叫管理員審核清單
    Then 回應狀態碼應為 403
