Feature: 社群登入：提供者預設端點的設定
  身為維運人員
  我希望只填 Client ID 與 Secret 就能啟用 Microsoft，不必知道各端點與租戶細節
  以便設定出錯的機會降到最低

  # 沒有覆寫 Issuer 時，Microsoft 使用 OpenIddict 內建的整合（租戶預設 common，處理多租戶 issuer 置換）。
  # 授權網址需向 Microsoft 取得 Discovery，測試環境不連外網，因此這裡只驗證「設定可啟動且出現在清單」。

  Scenario: 以預設端點啟用 Microsoft，主機可正常啟動並出現在提供者清單
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "microsoft"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "microsoft"
    And Microsoft 應以內建整合註冊，租戶為 common，回呼端點為本站的 microsoft 回呼，並要求 openid、email、profile

  Scenario: 以預設端點啟用 Microsoft 並指定自訂租戶時，採用指定的租戶
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "microsoft"，且設定 "Social:Microsoft:Tenant" 為 "organizations"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "microsoft"
    And Microsoft 應以內建整合註冊，租戶為 "organizations"，回呼端點為本站的 microsoft 回呼，並要求 openid、email、profile
