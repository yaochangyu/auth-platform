@demo-sites
Feature: 示範站台錯誤回應 traceId 與同時建立代稱衝突處理
  身為平台開發與維運人員
  我希望示範站台的所有錯誤回應都帶 traceId，且同時建立相同代稱時能正確回傳 409 衝突
  以免並行請求噴出 500 或缺少請求追蹤識別碼

  Background:
    Given 初始化 DemoHub 測試伺服器

  Scenario: 同時送出相同代稱建立示範站台時，一個成功、一個得到既有的衝突回應
    When 同時送出 2 筆相同代稱 "concurrent-shop" 的建立示範站台請求
    Then 應恰有 1 筆回應 201 與 1 筆回應 409
    And 409 衝突回應的標題應為 "站台代碼 concurrent-shop 已存在。" 且包含有效的 traceId
    And 資料庫中代稱 "concurrent-shop" 應只存在 1 筆示範站台

  Scenario: 同時送出相同代稱一鍵申請示範站台時，一個成功、一個得到既有的衝突回應
    Given 已連結開發者帳號且 developer-api 可正常建立申請單
    When 同時送出 2 筆相同代稱 "concurrent-provision" 的一鍵申請示範站台請求
    Then 應恰有 1 筆回應 201 與 1 筆回應 409
    And 409 衝突回應的標題應為 "站台代碼 concurrent-provision 已存在。" 且包含有效的 traceId
    And 資料庫中代稱 "concurrent-provision" 應只存在 1 筆示範站台

  Scenario: 其他唯一限制衝突不可誤報為代稱已存在
    Given 資料庫新增示範站台時回報唯一限制 "pk_demo_sites" 衝突
    When 呼叫 "POST /api/demo/sites (valid)"
    Then 回應狀態碼應為 500
    And 回應的 Problem Details 應包含有效的 traceId

  Scenario Outline: 示範站台與站台驗證錯誤回應皆包含有效的 traceId
    When 呼叫 "<端點>"
    Then 回應狀態碼應為 <狀態碼>
    And 回應的 Problem Details 應包含有效的 traceId

    Examples:
      | 端點                                        | 狀態碼 |
      | GET /api/demo/sites/non-existent-slug       | 404    |
      | POST /api/demo/sites (invalid)              | 400    |
      | POST /api/demo/sites/provision (unauth)     | 401    |
      | POST /api/demo/sites/x/issue-secret (unauth)| 401    |
      | GET /api/demo/sites/non-existent-slug/session | 404    |
