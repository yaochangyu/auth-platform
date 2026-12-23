Feature: 已啟用二階段驗證時變更 Email 需通過第二因子
  身為已啟用二階段驗證的會員
  我希望變更登入 Email 時，除密碼外還要通過第二因子
  以便只拿到密碼（或被盜用的 Session）的人無法把帳號轉到自己的信箱

  # 設計（ADR-0012）：第二因子驗證在「申請」這一步、改信箱之前；Email 驗證碼寄到「目前」信箱，
  # 所以僅憑密碼無法把驗證碼轉到他人信箱。第二因子錯誤與密碼錯誤、關閉 2FA 共用同一組退避與帳號累計。
  # 確認步驟（權杖寄到新信箱）不再重驗第二因子。未啟用 2FA 的流程完全不變（見 EmailChange.feature）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "tfa-mail@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "tfa-mail@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario Outline: 已啟用 Authenticator：密碼加上有效的第二因子才寄出確認信
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "<第二因子>" 申請將 Email 變更為 "tfa-new@example.com"
    Then 回應狀態碼應為 202
    And "tfa-new@example.com" 應收到 1 封主旨為 "請確認您的新 Email" 的信
    When 使用者以寄給會員 "tfa-mail@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 200
    And 會員 "tfa-mail@example.com" 目前的登入 Email 仍為 "tfa-new@example.com"

    Examples:
      | 第二因子       |
      | 目前的驗證碼   |
      | 第 1 組復原碼  |

  Scenario: 已啟用 Email 驗證碼：驗證碼寄到目前信箱，用它才能申請；確認後舊驗證碼作廢
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    And "tfa-mail@example.com" 應收到 2 封主旨為 "二階段驗證碼" 的信
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "最近寄到的 Email 驗證碼" 申請將 Email 變更為 "tfa-new2@example.com"
    Then 回應狀態碼應為 202
        When 使用者以寄給會員 "tfa-mail@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 200
    And 資料庫中會員 "tfa-new2@example.com" 應有 0 筆 Email 驗證碼

  Scenario: 申請成功不影響 Email 驗證碼因子本身，確認後仍可作為第二因子
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    And 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "最近寄到的 Email 驗證碼" 申請將 Email 變更為 "tfa-new3@example.com"
    And 使用者以寄給會員 "tfa-mail@example.com" 的權杖確認 Email 變更
    Then 會員 "tfa-new3@example.com" 仍可使用 Email 驗證碼作為第二因子

  Scenario: 已啟用 2FA 卻缺少第二因子會被拒絕，不寄信也不計失敗
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "不帶第二因子" 申請將 Email 變更為 "tfa-new4@example.com"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-required"
    And "tfa-new4@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "tfa-mail@example.com" 的失敗次數應為 0

  Scenario: 第二因子錯誤被拒絕、不寄信，並與其他失敗共用計數
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "錯誤的驗證碼 000000" 申請將 Email 變更為 "tfa-new5@example.com"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And "tfa-new5@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "tfa-mail@example.com" 的失敗次數應為 1

  Scenario: 密碼錯誤即使帶了正確的第二因子也被拒絕
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "tfa-mail@example.com" 以密碼 "Wrong-P@ssw0rd!" 並以 "目前的驗證碼" 申請將 Email 變更為 "tfa-new6@example.com"
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And "tfa-new6@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "tfa-mail@example.com" 的失敗次數應為 1

  Scenario: 連續 4 次第二因子錯誤即須等待，等待中連正確的第二因子也被拒絕
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "tfa-mail@example.com" 連續 4 次以錯誤的驗證碼申請變更 Email
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "目前的驗證碼" 申請將 Email 變更為 "tfa-new7@example.com"
    Then 回應狀態碼應為 429
    And "tfa-new7@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 未啟用 2FA 時流程不變，多帶的第二因子欄位被忽略
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "錯誤的驗證碼 000000" 申請將 Email 變更為 "tfa-new8@example.com"
    Then 回應狀態碼應為 202
    And "tfa-new8@example.com" 應收到 1 封主旨為 "請確認您的新 Email" 的信

  Scenario: 其他會員的復原碼不能拿來通過，也不會被消耗
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    And 系統有一名狀態為 "Active" 的會員 "tfa-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "tfa-other@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "tfa-other@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "另一位會員的第 1 組復原碼" 申請將 Email 變更為 "tfa-new9@example.com"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "tfa-other@example.com" 的二階段驗證狀態應為 Authenticator "已綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 10 組復原碼

  Scenario: 錯誤的 Email 驗證碼被拒絕並計失敗
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "錯誤的 Email 驗證碼 000000" 申請將 Email 變更為 "tfa-new10@example.com"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "tfa-mail@example.com" 的失敗次數應為 1
    And "tfa-new10@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 復原碼用過即作廢，冷卻後不能再用
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "第 1 組復原碼" 申請將 Email 變更為 "tfa-new11@example.com"
    And 時間經過 61 秒
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "第 1 組復原碼" 申請將 Email 變更為 "tfa-new12@example.com"
    Then 回應狀態碼應為 400
    And "tfa-new12@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 等待中連沒帶第二因子也回 429，不能借此探測密碼
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "tfa-mail@example.com" 連續 4 次以錯誤的驗證碼申請變更 Email
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "不帶第二因子" 申請將 Email 變更為 "tfa-new13@example.com"
    Then 回應狀態碼應為 429

  Scenario: 申請成功後失敗次數歸零
    Given 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "tfa-mail@example.com" 連續 3 次以錯誤的驗證碼申請變更 Email
    When 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 並以 "目前的驗證碼" 申請將 Email 變更為 "tfa-new14@example.com"
    Then 回應狀態碼應為 202
    And 會員 "tfa-mail@example.com" 的失敗次數應為 0

  Scenario: 啟用 2FA 前申請的變更，啟用後不能再確認
    Given 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "tfa-new15@example.com"
    And 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Authenticator"
    When 使用者以寄給會員 "tfa-mail@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 410
    And 會員 "tfa-mail@example.com" 目前的登入 Email 仍為 "tfa-mail@example.com"

  Scenario: 啟用 Email 驗證碼前申請的變更，啟用後同樣不能再確認
    Given 會員 "tfa-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "tfa-new16@example.com"
    And 會員 "tfa-mail@example.com" 的第二因子設定為 "只有 Email"
    When 使用者以寄給會員 "tfa-mail@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 410
