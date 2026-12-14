Feature: 清除過期的信任裝置與 Email 驗證碼
  身為維運人員
  我希望已過期的信任裝置記錄與 Email 二階段驗證碼會被定期清掉
  以免資料表無限成長，同時不影響仍有效的資料

  # 背景服務每小時執行一次，只刪「已過期」的列；有效期內的列（含已使用但未過期的驗證碼，
  # 其 SentAt 仍用於 1 分鐘發送間隔）一律保留。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "purge-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 系統有一名狀態為 "Active" 的會員 "purge-b@example.com"，密碼為 "P@ssw0rd2026!"

  Scenario: 過期的信任裝置被清除，有效的保留
    Given 會員 "purge-a@example.com" 有一筆已過期 1 天的信任裝置與一筆還有 10 天才過期的信任裝置
    And 會員 "purge-b@example.com" 有一筆已過期 1 天的信任裝置
    When 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 1 筆信任裝置
    And 會員 "purge-b@example.com" 應剩 0 筆信任裝置

  Scenario: 過期的 Email 驗證碼被清除，有效的（含已使用但未過期的）保留
    Given 會員 "purge-a@example.com" 有一筆已過期 1 天的 Email 驗證碼
    And 會員 "purge-b@example.com" 有一筆已使用但還有 10 天才過期的 Email 驗證碼
    When 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 0 筆 Email 驗證碼
    And 會員 "purge-b@example.com" 應剩 1 筆 Email 驗證碼

  Scenario: 重複執行不出錯，沒有過期資料時什麼都不動
    Given 會員 "purge-a@example.com" 有一筆已過期 1 天的信任裝置與一筆還有 10 天才過期的信任裝置
    When 過期資料清除作業的排程時間到來
    And 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 1 筆信任裝置

  Scenario: 已使用且已過期的 Email 驗證碼同樣被清除
    Given 會員 "purge-a@example.com" 有一筆已使用且已過期 1 天的 Email 驗證碼
    When 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 0 筆 Email 驗證碼
