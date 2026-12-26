Feature: 錯誤不得被吞掉（#173）
  身為維運人員與會員
  我希望設定錯誤會讓服務啟動失敗、同一個確認連結只生效一次
  以便不會帶著沒同步的 Client 上線，也不會收到重複的通知信

  # ---------- 啟動時同步內建 Client（使用獨立的空資料庫，避免污染共用資料） ----------

  Scenario: 追加的回呼網址不合法時，服務應啟動失敗
    Given 一個獨立的資料庫，內建 Client 已同步完成
    When 另一台伺服器以追加回呼網址 "http://localhost/callback#fragment" 啟動
    Then 該伺服器應啟動失敗

  Scenario: 追加的回呼網址不合法時，該網址不得寫進資料庫
    Given 一個獨立的資料庫，內建 Client 已同步完成
    When 另一台伺服器以追加回呼網址 "http://localhost/callback#fragment" 啟動
    Then 內建 Client "member-web-spa" 的回呼網址不應包含 "#fragment"

  Scenario: 建立某個內建 Client 時被別的實例搶先寫入，其餘 Client 仍應建立
    Given 一個獨立的空資料庫
    And 建立第一個內建 Client 之前，另一個實例搶先寫入 "member-web-spa"
    When 伺服器以該獨立資料庫啟動
    Then 模擬的插隊應已改到 1 筆資料
    And 該伺服器應啟動成功
    And 資料庫應有內建 Client "member-web-spa、native-mobile-app、demo-third-party-app、developer-web、admin-web"

  # ---------- 並行確認同一個 Email 變更連結（沒有 email_otps 列） ----------

  Scenario: 同一個確認連結並行送出兩次，只能成功一次、只寄一封通知
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "twice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "twice@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "twice-new@example.com"
    And 兩個確認請求盡量同時寫入（最多等 5 秒）
    When 使用者同時以寄到 "twice-new@example.com" 的權杖送出兩次 Email 變更確認
    Then 模擬的資料庫錯誤應已發生
    And 兩次確認的狀態碼應為一個 200、一個 410
    And "twice@example.com" 應收到 1 封主旨為 "您的登入 Email 已變更" 的信
    And 會員 "twice@example.com" 目前的登入 Email 應為 "twice-new@example.com"
