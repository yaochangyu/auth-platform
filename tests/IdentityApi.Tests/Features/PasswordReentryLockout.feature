Feature: 重新輸入密碼的敏感操作，輸錯密碼計入鎖定並限流
  身為會員
  我希望握有 Session 的人無法在敏感操作上無限次猜我的密碼
  以免被盜用的 Session 變成離線破解密碼的跳板

  # 設計（#79）：已登入會員的「重新輸入密碼」與登入共用同一組失敗計數與鎖定政策（連續 5 次鎖 15 分鐘，
  # 鎖定中回 423 且不比對密碼）；這些端點另套用與登入同等級的限流（每 IP＋路徑每分鐘 15 次，超過回 429）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "reentry@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "reentry@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario Outline: 輸錯密碼累計失敗，第 5 次起鎖定，鎖定中連正確密碼也被拒絕
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 4 次
    Then 回應狀態碼應為 401
    And 會員 "reentry@example.com" 的失敗次數應為 4
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 423
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/account-locked"
    And 回應內容的 failedLoginAttempts 應為 5
    And 回應內容的 lockoutEndAt 應為 15 分鐘後的 UTC 時間戳記
    When 會員 "reentry@example.com" 以正確密碼呼叫 "<操作>"
    Then 回應狀態碼應為 423
    And 以 Email "reentry@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 423

    Examples:
      | 操作             |
      | 改密碼           |
      | 登出所有裝置     |
      | 變更手機         |
      | 申請變更 Email   |
      | 綁定 Authenticator |
      | 寄出 Email 驗證碼 |

  Scenario: 與登入失敗共用同一組計數
    Given 以 Email "reentry@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 3 次
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 401
    And 會員 "reentry@example.com" 的失敗次數應為 4
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "改密碼" 1 次
    Then 回應狀態碼應為 423

  Scenario: 鎖定 15 分鐘後解除，正確密碼可再操作
    Given 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 5 次
    When 時間經過 901 秒
    And 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200

  Scenario Outline: 已啟用 2FA 的會員，需第二因子的操作同樣錯 5 次鎖定
    Given 會員 "reentry@example.com" 的第二因子設定為 "兩者皆有"
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 4 次
    Then 回應狀態碼應為 401
    And 會員 "reentry@example.com" 的失敗次數應為 4
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 423

    Examples:
      | 操作             |
      | 關閉二階段驗證   |
      | 重新產生復原碼   |
      | 解除 Email 驗證碼 |

  Scenario: 有 2FA 但沒帶第二因子的變更 Email，密碼錯誤同樣計失敗
    Given 會員 "reentry@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "申請變更 Email" 5 次
    Then 回應狀態碼應為 423

  Scenario: 未啟用 2FA：密碼正確即歸零，之後再錯從 1 開始
    Given 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 4 次
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200
    And 會員 "reentry@example.com" 的失敗次數應為 0
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 401
    And 會員 "reentry@example.com" 的失敗次數應為 1

  Scenario: 已啟用 2FA：密碼正確不歸零，避免用正確密碼反覆重置來無限猜第二因子
    Given 會員 "reentry@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 4 次
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200
    And 會員 "reentry@example.com" 的失敗次數應為 4
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 423

  Scenario Outline: 超過限流上限回 429（與登入同等級：第 15 次仍是 423，第 16 次才 429）
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 15 次
    Then 回應狀態碼應為 423
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 429

    Examples:
      | 操作             |
      | 改密碼           |
      | 登出所有裝置     |
      | 變更手機         |
      | 申請變更 Email   |
      | 綁定 Authenticator |
      | 寄出 Email 驗證碼 |

  Scenario: 並行送出 10 次錯誤密碼，只會比對 5 次，其餘直接被鎖定拒絕
    When 會員 "reentry@example.com" 並行以錯誤密碼呼叫 "登出所有裝置" 10 次
    Then 並行的回應中狀態碼 401 應有 4 次
    And 並行的回應中狀態碼 423 應有 6 次
    And 會員 "reentry@example.com" 的失敗次數應為 5

  Scenario: 重新輸入密碼的失敗與鎖定中被拒，都寫入登入紀錄（登入方式 reentry）
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 5 次
    Then 會員 "reentry@example.com" 的登入紀錄中應有 5 筆失敗且原因為 "invalid-password" 登入方式為 "reentry" 的紀錄
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 會員 "reentry@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "account-locked" 登入方式為 "reentry" 的紀錄

  Scenario: 重新輸入密碼成功不寫登入紀錄
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 會員 "reentry@example.com" 的登入紀錄中應有 0 筆成功且登入方式為 "reentry" 的紀錄
