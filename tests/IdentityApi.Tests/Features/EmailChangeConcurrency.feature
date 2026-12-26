Feature: 並行申請 Email 變更
  身為會員
  我希望同時送出的兩次變更申請只有一次生效
  以便任何時候都只有一個有效的變更權杖

  # 工單 #174。延後變更權杖的寫入，讓兩個請求穩定重疊。
  # 後到者視同 60 秒冷卻中（429），見 EmailChange.feature。

  Background:
    Given 放慢變更權杖寫入的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "twice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "twice@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 首次申請就並行送出兩次
    When 會員 "twice@example.com" 同時申請將 Email 變更為 "first-a@example.com" 與 "first-b@example.com"
    Then 會員 "twice@example.com" 應只有 1 個有效的 Email 變更權杖
    And 兩次申請的回應狀態碼應為 202 與 429

  Scenario: 冷卻結束後並行送出兩次
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "earlier@example.com"
    And 時間經過 60 秒
    When 會員 "twice@example.com" 同時申請將 Email 變更為 "later-a@example.com" 與 "later-b@example.com"
    Then 會員 "twice@example.com" 應只有 1 個有效的 Email 變更權杖
    And 兩次申請的回應狀態碼應為 202 與 429

  Scenario: 冷卻結束後重新申請與確認舊權杖並行
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "earlier@example.com"
    And 時間經過 60 秒
    When 會員 "twice@example.com" 申請變更為 "newer@example.com" 並同時確認寄到 "earlier@example.com" 的舊權杖
    Then 重新申請應回應 202 且確認舊權杖應回應 410
    And 會員 "twice@example.com" 目前的登入 Email 仍為 "twice@example.com"
