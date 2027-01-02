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
    And 清除作業日誌應包含 "1 筆過期的 Email 驗證碼"

  Scenario: 重複執行不出錯，沒有過期資料時什麼都不動
    Given 會員 "purge-a@example.com" 有一筆已過期 1 天的信任裝置與一筆還有 10 天才過期的信任裝置
    When 過期資料清除作業的排程時間到來
    Then 清除作業日誌應包含 "1 筆過期的信任裝置"
    When 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 1 筆信任裝置

  Scenario: 已使用且已過期的 Email 驗證碼同樣被清除
    Given 會員 "purge-a@example.com" 有一筆已使用且已過期 1 天的 Email 驗證碼
    When 過期資料清除作業的排程時間到來
    Then 會員 "purge-a@example.com" 應剩 0 筆 Email 驗證碼

  Scenario: 簡訊驗證碼保留 2 天（供每日額度計算），超過才清除
    Given 有一筆 3 天前建立的簡訊驗證碼與一筆 1 天前建立的簡訊驗證碼，手機為 "0912000070"
    When 過期資料清除作業的排程時間到來
    Then 手機 "0912000070" 應剩 1 筆簡訊驗證碼
    And 清除作業日誌應包含 "1 筆超過保留期限的簡訊驗證碼"

  Scenario: 忘記密碼冷卻紀錄保留 1 天，超過才清除
    Given 有一筆 2 天前與一筆 1 小時前的忘記密碼冷卻紀錄，Email 為 "purge-cooldown@example.com"
    When 過期資料清除作業的排程時間到來
    Then Email "purge-cooldown@example.com" 應只剩 1 小時前的那筆忘記密碼冷卻紀錄

  Scenario: 註冊驗證權杖逾期後保留 7 天才清除，註冊冷卻紀錄保留 1 天才清除
    Given 有一筆過期 8 天的註冊驗證權杖與一筆過期 2 天的註冊驗證權杖，Email 為 "purge-reg@example.com"
    And 有一筆 2 天前與一筆 1 小時前的註冊冷卻紀錄，Email 為 "purge-reg-cooldown@example.com"
    When 過期資料清除作業的排程時間到來
    Then Email "purge-reg@example.com" 應只剩 1 筆過期 2 天的註冊驗證權杖
    And Email "purge-reg-cooldown@example.com" 應只剩 1 小時前的那筆註冊冷卻紀錄
    And 清除作業日誌應包含 "1 筆過期的註冊驗證權杖"

  # #112：退避閒置滿 24 小時清除；不存在帳號的累計閒置滿 30 天清除，已停用與會員的紀錄保留。
  Scenario: 退避與不存在帳號的累計依閒置時間清除
    Given 有下列閒置的帳號累計紀錄
      | 名稱           | 類型   | 閒置天數 | 停用 |
      | idle-ghost     | 不存在 | 31       | 否   |
      | recent-ghost   | 不存在 | 29       | 否   |
      | disabled-ghost | 不存在 | 31       | 是   |
      | idle-member    | 會員   | 31       | 否   |
    And 有閒置 25 小時的退避紀錄 "idle-backoff" 與閒置 12 小時的退避紀錄 "recent-backoff"
    When 過期資料清除作業的排程時間到來
    Then 仍保留的帳號累計紀錄應為 "disabled-ghost,idle-member,recent-ghost"
    And 仍保留的退避紀錄應為 "recent-backoff"

  Scenario: 清除作業只刪嚴格小於目前時間的社群回呼票證，恰好到期當下保留，且僅在有清除時記錄日誌
    Given 有一筆剛好在 1 小時後到期的社群回呼票證
    When 過期資料清除作業的排程時間恰好到來
    Then 該筆社群回呼票證應仍保留
    And 清除作業日誌不應包含 "已清除 0 筆過期的信任裝置、0 筆過期的 Email 驗證碼、0 筆超過保留期限的簡訊驗證碼、0 筆過期社群補填票證、0 筆過期社群回呼票證與 0 筆過期的註冊驗證權杖"
    Given 有一筆已過期 1 小時的社群回呼票證
    When 過期資料清除作業的排程時間到來
    Then 已過期的社群回呼票證應已清除
    And 清除作業日誌應包含 "筆過期社群回呼票證"
    And 清除作業日誌不應包含 "0 筆過期社群回呼票證"

  Scenario: 過期的社群補填票證被清除，未過期的保留，並記錄清除數量
    Given 有一筆已過期 1 小時的社群補填票證與一筆還有 1 小時才過期的社群補填票證
    When 過期資料清除作業的排程時間到來
    Then 應只剩 1 筆未過期的社群補填票證
    And 清除作業日誌應包含 "1 筆過期社群補填票證"
