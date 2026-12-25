Feature: 審核通知信的 SMTP 寄送結果
  身為維運人員
  我希望 SMTP 伺服器已收下的通知信被記錄為寄送成功
  以免依錯誤日誌誤判申請人沒收到信

  Scenario: SMTP 收信後 QUIT 逾時，通知信仍視為寄送成功
    Given 初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器收信後對 QUIT 保持靜默
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全"
    Then 回應狀態碼應為 200
    And SMTP 伺服器應收到 1 封信
    And SMTP 伺服器應收到 QUIT
    And 應記錄通知信寄送成功至 "dev@example.com"
    And 不應有任何 Error 日誌

  Scenario: SMTP 拒收通知信，仍記為寄送失敗且不影響審核結果
    Given 初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器拒收信件
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全"
    Then 回應狀態碼應為 200
    And SMTP 伺服器應收到 0 封信
    And 應記錄通知信寄送失敗至 "dev@example.com"
    And 不應記錄通知信寄送成功
