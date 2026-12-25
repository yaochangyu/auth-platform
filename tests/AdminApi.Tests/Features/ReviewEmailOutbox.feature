Feature: 審核通知信走 Transactional Outbox
  身為平台管理員
  我希望審核結果與通知信在同一個交易寫入，由背景服務寄送
  以免 SMTP 緩慢時看到逾時，或通知信遺失

  Scenario: SMTP 靜默時審核 API 仍立即回應，通知信留在 outbox 待寄
    Given 初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器接受連線後完全不回應
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全"
    Then 回應狀態碼應為 200
    And 審核請求應在 5 秒內回應
    And SMTP 伺服器不應收到任何連線
    And outbox 應有 1 封待寄信給 "dev@example.com"

  Scenario: 審核提交後請求中斷，通知信仍留在 outbox 待寄
    Given 初始化使用 SMTP 寄信的 Admin API 測試伺服器，SMTP 伺服器接受連線後完全不回應
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 核准專案 "B1"，審核提交後立即中斷請求
    Then 專案 "B1" 的狀態仍為 "Active"
    And outbox 應有 1 封待寄信給 "dev@example.com"

  Scenario: outbox 寫入失敗時審核一併回滾
    Given 初始化 Admin API 測試伺服器
    And 平台上有應用專案 "OutboxFails"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "OutboxFails" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    And 資料庫拒絕寫入主旨含 "OutboxFails" 的 outbox 訊息
    When 管理員 "Root" 將專案 "OutboxFails" 的狀態改為 "Active"，原因 "資料齊全"
    Then 回應狀態碼應為 500
    And 專案 "OutboxFails" 的狀態仍為 "PendingReview"
    And 專案 "OutboxFails" 的 OAuth Client 應仍標記為待審核
    And 不應寄出任何審核通知信

  Scenario: 審核交易回滾時不寄信
    Given 初始化 Admin API 測試伺服器
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    And 資料庫拒絕寫入專案 "B1" 的稽核紀錄
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全"
    Then 回應狀態碼應為 500
    And 專案 "B1" 的狀態仍為 "PendingReview"
    And 不應寄出任何審核通知信
