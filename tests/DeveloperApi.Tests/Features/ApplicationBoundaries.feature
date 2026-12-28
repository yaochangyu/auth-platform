Feature: 開發者後台的隔離、驗證與設定邊界
  身為開發者
  我希望被拒絕的操作不留下任何變更，且我的操作不影響他人或其他應用
  以便放心管理自己的應用程式

  Background:
    Given 初始化 Developer API 測試伺服器
    And 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核

  Scenario: 他人拿到真實的金鑰識別碼也無法撤銷
    Given 開發者 "Alice" 已為專案 "Alice-1" 建立 API Key，範疇 "profile"，到期 ""
    When 開發者 "Bob" 撤銷專案 "Alice-1" 的第 1 把 API Key
    Then 回應狀態碼應為 404
    When 以第 1 把 API Key 簽章呼叫 M2M 連線檢查端點
    Then 回應狀態碼應為 200

  Scenario: 擁有者作廢不存在的 Secret 回傳 404
    Given 開發者 "Alice" 已將專案 "Alice-1" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-1" 產生 Client Secret
    When 開發者 "Alice" 對專案 "Alice-1" 執行 作廢 Client Secret
    Then 回應狀態碼應為 404

  Scenario: 更新 OAuth 設定保留既有的 Secret，offline_access 範疇同步授予 Refresh Token
    Given 開發者 "Alice" 已將專案 "Alice-1" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-1" 產生 Client Secret
    Then Auth Server 中專案 "Alice-1" 的 Client 是否允許 Refresh Token 應為 "否"
    When 開發者 "Alice" 設定專案 "Alice-1" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback"、Post Logout URIs ""、範疇 "openid、offline_access"
    Then 回應狀態碼應為 200
    And 回應的 Secret 清單應有 1 組
    And Auth Server 中專案 "Alice-1" 的 Client 是否允許 Refresh Token 應為 "是"

  Scenario: 過渡期恰好屆滿的 Secret 即視為過期
    Given 開發者 "Alice" 已將專案 "Alice-1" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-1" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-1" 產生 Client Secret
    And 時間已經過了 24 小時
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 第 1 組 Secret 的狀態應為 "Expired"

  Scenario: Secret 過渡期依組態調整
    Given 測試伺服器改以 Secret 過渡期 1 小時重新啟動
    And 開發者 "Alice" 已建立專案 "Alice-2"
    And 專案 "Alice-2" 已通過管理員審核
    And 開發者 "Alice" 已將專案 "Alice-2" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-2" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-2" 產生 Client Secret
    And 時間已經過了 1 小時
    When 開發者 "Alice" 取得專案 "Alice-2" 的 OAuth 設定
    Then 第 1 組 Secret 的狀態應為 "Expired"

  Scenario: 退件中的應用儲存 OAuth 設定後 Client 維持待審核
    Given 專案 "Alice-1" 已被管理員退件，原因 "回呼網址有誤"
    When 開發者 "Alice" 設定專案 "Alice-1" 的 OAuth Client：類型 "Public"、Redirect URIs "https://app.example.com/fixed"、Post Logout URIs ""、範疇 "openid"
    Then 回應狀態碼應為 200
    And Auth Server 中專案 "Alice-1" 的 Client 應標記為待審核

  Scenario: 修改內容驗證失敗時回傳 400 且不套用
    When 開發者 "Alice" 將專案 "Alice-1" 更新為名稱 ""
    Then 回應狀態碼應為 400
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice-1"

  Scenario: 重新送審驗證失敗回傳 400，他人重新送審回傳 404
    Given 專案 "Alice-1" 已被管理員退件，原因 "用途不明"
    When 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 ""、用途 "補充用途" 並重新送出審核
    Then 回應狀態碼應為 400
    When 開發者 "Bob" 將專案 "Alice-1" 修改為名稱 "搶走"、用途 "補充用途" 並重新送出審核
    Then 回應狀態碼應為 404
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice-1"

  Scenario: 選填網址傳空字串視為未填，未申請欄位時回傳空陣列
    When 開發者 "Alice" 以空字串的 Logo、官網與團隊建立專案 "空白選填"
    Then 回應狀態碼應為 201
    And 回應的 logoUrl、homepageUrl、organizationName 應為 null
    And 回應的生效中欄位應有 0 筆
    And 回應的待審欄位應有 0 筆

  Scenario: 專案清單包含各應用的欄位申請
    Given 開發者 "Alice" 已建立含欄位授權的專案 "清單欄位應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    When 開發者 "Alice" 取得自己的專案清單
    Then 清單中專案 "清單欄位應用" 的待審欄位應為 "nickname"
    And 清單中專案 "Alice-1" 的生效中與待審欄位應為空陣列

  Scenario: 縮減一個應用的欄位不影響其他應用，並撤下本應用先前的待審申請
    Given 開發者 "Alice" 已建立含欄位授權的專案 "甲應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 專案 "甲應用" 的欄位申請已核准上線
    And 開發者 "Alice" 已建立含欄位授權的專案 "乙應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 專案 "乙應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "乙應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |
    Then 回應的欄位變更狀態應為 "PendingReview"
    When 開發者 "Alice" 更新已上線專案 "甲應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |
    And 開發者 "Alice" 更新已上線專案 "甲應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    Then 回應的欄位變更狀態應為 "None"
    And 回應的待審欄位應有 0 筆
    And 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    When 開發者 "Alice" 檢視專案 "乙應用"
    Then 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 回應的待審欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |

  Scenario: API Secret 的金鑰環寫入指定目錄，並以固定的應用名稱保護
    Given 測試伺服器改以暫存金鑰目錄重新啟動
    And 開發者 "Alice" 已建立專案 "Alice-3"
    And 專案 "Alice-3" 已通過管理員審核
    And 開發者 "Alice" 已為專案 "Alice-3" 建立 API Key，範疇 "profile"，到期 ""
    Then 以該金鑰目錄與應用名稱 "auth-platform" 可解開專案 "Alice-3" 保存的 API Secret
