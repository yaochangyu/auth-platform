Feature: 首次啟動建立的管理員可使用管理後台
  身為部署平台的人
  我希望以啟動權杖建立的管理員能直接登入管理後台
  以便不必手動修改資料庫

  Scenario: 新建立的第一位管理員換得 role=admin 的 Token 並呼叫 admin-api
    Given 在沒有任何管理員的獨立資料庫上初始化 E2E 測試環境
    And 以啟動權杖建立第一位管理員 "Root" 並登入會員中心
    When 會員 "Root" 以 admin-web 走完授權碼流程並換票
    Then 回應狀態碼應為 200
    And 該 Access Token 的 role 應為 "admin"
    When 以該 Access Token 呼叫管理員審核清單
    Then 回應狀態碼應為 200
