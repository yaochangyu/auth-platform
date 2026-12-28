Feature: 應用專案修改與重送的資料庫列鎖並行保護
  身為開發者與平台管理員
  我希望重新送審、修改應用專案與修改 OAuth 設定在交易內先鎖住應用專案列再檢查狀態
  以便並行核准或重新送審時不會以過時狀態覆蓋最新結果

  Background:
    Given 初始化可攔截應用專案交易外讀取的測試伺服器

  Scenario: 重新送審期間專案已被管理員核准為 Active 時，應回傳 409 且不覆蓋核准結果
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步將專案 "Alice-1" 修改為名稱 "Alice 重送覆蓋"、用途 "重送用途" 並重新送出審核
    And 等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 "Alice-1" 為名稱 "Alice 先送出" 並由管理員核准後放行
    Then 回應狀態碼應為 409
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"
    And 回應的專案名稱應為 "Alice 先送出"
    And Auth Server 中專案 "Alice-1" 的 Client 不應標記為待審核
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice 先送出"

  Scenario: 修改應用專案期間專案已被重新送審為 PendingReview 時，應回傳 409 且不覆蓋名稱與 Client 顯示名稱
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步將專案 "Alice-1" 更新為名稱 "舊狀態偷改名稱"
    And 等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 "Alice-1" 為名稱 "Alice 重送新版"、用途 "已補充說明" 並放行
    Then 回應狀態碼應為 409
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "PendingReview"
    And 回應的專案名稱應為 "Alice 重送新版"
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice 重送新版"

  Scenario: 修改應用專案期間專案已變成 Active 時，應允許修改並回傳 200 且維持 Active
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步將專案 "Alice-1" 更新為名稱 "Alice 核准後改名"
    And 等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 "Alice-1" 為名稱 "Alice 先送出" 並由管理員核准後放行
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice 核准後改名"
    And 回應的專案狀態應為 "Active"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"
    And 回應的專案名稱應為 "Alice 核准後改名"
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice 核准後改名"

  Scenario: 修改 OAuth 設定讀到 Rejected 後等待期間經重新送審並核准為 Active，應回傳 200 且 Client 不被標為待審核
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步設定專案 "Alice-1" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/after-approve"、Post Logout URIs ""、範疇 "openid、profile、email"
    And 等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 "Alice-1" 為名稱 "Alice 重送並核准" 並由管理員核准後放行
    Then 回應狀態碼應為 200
    And 回應的客戶端類型應為 "Confidential"
    And 回應的 Redirect URIs 應為 "https://app.example.com/after-approve"
    And 回應的範疇應為 "openid、profile、email"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"
    And Auth Server 中專案 "Alice-1" 的 Client 不應標記為待審核
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應的 Redirect URIs 應為 "https://app.example.com/after-approve"

  Scenario: 修改 OAuth 設定讀到 Rejected 後等待期間變成 PendingReview 時，應回傳 409 且設定不變
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步設定專案 "Alice-1" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://evil.example.com/overwrite"、Post Logout URIs ""、範疇 "openid"
    And 等待該請求讀取狀態或等待列鎖後，在外部交易完成重新送審專案 "Alice-1" 為名稱 "Alice 重送新版"、用途 "已補充說明" 並放行
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "申請單審核中，鎖定無法修改 OAuth 設定。"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "PendingReview"
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應狀態碼應為 200
    And 回應的客戶端類型應為 "Confidential"
    And 回應的 Redirect URIs 應為 "https://app.example.com/v2/callback"
    And 回應的範疇應為 "openid、profile、email"

  Scenario: 兩個重新送審請求重疊時，應只有一個成功，另一個回傳 409
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 同時送出兩次專案 "Alice-1" 的重新送審，兩者都讀取狀態或等待列鎖後放行
    Then 兩個重疊請求應一個回傳 200、另一個回傳 409
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應的專案狀態應為 "PendingReview"

  Scenario: 修改應用專案遇到 OpenIddict 並行衝突時，應回傳 409 且資料回滾
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    And 已啟用 Client 讀取閘門
    When 開發者 "Alice" 非同步將專案 "Alice-1" 更新為名稱 "並行改名失敗"
    And 等待該請求讀取 Client 後由另一連線更新專案 "Alice-1" 的 Client 並行權杖並放行
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "Client 設定同時被其他請求修改，請重新載入後再試。"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice-1"
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice-1"

  Scenario: 重新送審遇到 OpenIddict 並行衝突時，應回傳 409 且資料回滾
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 已啟用 Client 讀取閘門
    When 開發者 "Alice" 非同步將專案 "Alice-1" 修改為名稱 "並行重送失敗"、用途 "重送用途" 並重新送出審核
    And 等待該請求讀取 Client 後由另一連線更新專案 "Alice-1" 的 Client 並行權杖並放行
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "Client 設定同時被其他請求修改，請重新載入後再試。"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Rejected"
    And 回應的專案名稱應為 "Alice-1"

  Scenario: 修改 OAuth 設定遇到 OpenIddict 並行衝突時，應回傳 409 且設定不變、應用列可再上鎖
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    And 開發者 "Alice" 已將專案 "Alice-1" 設為 Confidential Client
    And 已啟用 Client 讀取閘門
    When 開發者 "Alice" 非同步設定專案 "Alice-1" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://evil.example.com/conflict"、Post Logout URIs ""、範疇 "openid"
    And 等待該請求讀取 Client 後由另一連線更新專案 "Alice-1" 的 Client 並行權杖並放行
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "Client 設定同時被其他請求修改，請重新載入後再試。"
    And 專案 "Alice-1" 的應用列應可立即以 FOR UPDATE NOWAIT 上鎖
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應狀態碼應為 200
    And 回應的 Redirect URIs 應為 "https://app.example.com/callback"
    When 開發者 "Alice" 查詢專案 "Alice-1" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 2

  Scenario: 發行 Client Secret 期間專案已被停用時，應回傳 409 且不發出 Secret
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    And 開發者 "Alice" 已將專案 "Alice-1" 設為 Confidential Client
    And 外部交易已先鎖定專案 "Alice-1"
    When 開發者 "Alice" 非同步為專案 "Alice-1" 產生 Client Secret
    And 等待該請求讀取狀態或等待列鎖後，在外部交易將專案 "Alice-1" 停用並放行
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "應用程式尚未核准上線，無法發行 Client Secret。"
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應狀態碼應為 200
    And 回應的 Secret 清單應有 0 組
