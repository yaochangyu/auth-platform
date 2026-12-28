Feature: 應用專案的授權會員數統計（Active Grants）
  身為開發者
  我希望在應用專案詳情與清單看到目前獲得多少會員的有效永久授權
  以便掌握應用的實際採用情形，且不洩漏任何會員個資

  Background:
    Given 初始化 Developer API 測試伺服器
    And 開發者 "Alice" 已建立專案 "App-A"
    And 專案 "App-A" 已通過管理員審核
    And 開發者 "Alice" 已建立專案 "App-B"
    And 專案 "App-B" 已通過管理員審核

  Scenario: 沒有任何授權的專案，詳情與清單的授權會員數皆為 0
    When 開發者 "Alice" 檢視專案 "App-A"
    Then 回應狀態碼應為 200
    And 回應的授權會員數應為 0
    When 開發者 "Alice" 取得自己的專案清單
    Then 清單中專案 "App-A" 的授權會員數應為 0

  Scenario: 同一會員對同一應用有多筆有效永久授權時只計算一次
    Given 會員 "M1" 對專案 "App-A" 有 2 筆有效永久授權
    And 會員 "M2" 對專案 "App-A" 有 1 筆有效永久授權
    When 開發者 "Alice" 檢視專案 "App-A"
    Then 回應狀態碼應為 200
    And 回應的授權會員數應為 2
    When 開發者 "Alice" 取得自己的專案清單
    Then 清單中專案 "App-A" 的授權會員數應為 2

  Scenario: 已撤銷或非永久授權不計入授權會員數
    Given 會員 "M1" 對專案 "App-A" 有 1 筆有效永久授權
    And 會員 "M2" 對專案 "App-A" 有 1 筆已撤銷永久授權
    And 會員 "M3" 對專案 "App-A" 有 1 筆有效臨時授權
    When 開發者 "Alice" 檢視專案 "App-A"
    Then 回應狀態碼應為 200
    And 回應的授權會員數應為 1

  Scenario: 其他應用的有效永久授權不計入本應用
    Given 會員 "M1" 對專案 "App-A" 有 1 筆有效永久授權
    And 會員 "M2" 對專案 "App-B" 有 1 筆有效永久授權
    And 會員 "M3" 對專案 "App-B" 有 1 筆有效永久授權
    When 開發者 "Alice" 檢視專案 "App-A"
    Then 回應狀態碼應為 200
    And 回應的授權會員數應為 1
    When 開發者 "Alice" 檢視專案 "App-B"
    Then 回應狀態碼應為 200
    And 回應的授權會員數應為 2
