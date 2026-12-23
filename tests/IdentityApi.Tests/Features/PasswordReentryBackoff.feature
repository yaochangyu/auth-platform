Feature: 重新輸入密碼的敏感操作，套用同一套失敗退避並限流
  身為會員
  我希望握有 Session 的人無法在敏感操作上無限次猜我的密碼
  以免被盜用的 Session 變成離線破解密碼的跳板

  # 設計（#79、#112）：已登入會員的「重新輸入密碼」與登入共用同一組退避與帳號累計（docs/specs/login-backoff.md）；
  # 這些端點另套用與登入同等級的限流（每 IP＋路徑每分鐘 15 次，超過回 429）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "reentry@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "reentry@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario Outline: 第 4 次失敗起要求等待，等待中連正確密碼也被拒
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 3 次
    Then 回應狀態碼應為 401
    And 回應不應要求等待
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 401
    And 回應應要求等待 5 秒
    When 會員 "reentry@example.com" 以正確密碼呼叫 "<操作>"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 以 Email "reentry@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 429
    And 會員 "reentry@example.com" 的失敗次數應為 4

    Examples:
      | 操作               |
      | 改密碼             |
      | 登出所有裝置       |
      | 變更手機           |
      | 申請變更 Email     |
      | 綁定 Authenticator |
      | 寄出 Email 驗證碼  |

  Scenario: 與登入失敗共用同一組退避
    Given 以 Email "reentry@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 3 次
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 401
    And 回應應要求等待 5 秒
    When 會員 "reentry@example.com" 以正確密碼呼叫 "改密碼"
    Then 回應狀態碼應為 429

  Scenario: 等待期滿後正確密碼可再操作
    Given 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 4 次
    When 時間經過 5 秒
    And 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200

  Scenario Outline: 已啟用 2FA 的會員，需第二因子的操作適用同一套退避
    Given 會員 "reentry@example.com" 的第二因子設定為 "兩者皆有"
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 4 次
    Then 回應狀態碼應為 401
    And 回應應要求等待 5 秒
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 429

    Examples:
      | 操作              |
      | 關閉二階段驗證    |
      | 重新產生復原碼    |
      | 解除 Email 驗證碼 |

  Scenario: 有 2FA 但沒帶第二因子的變更 Email，密碼錯誤同樣計失敗
    Given 會員 "reentry@example.com" 的第二因子設定為 "只有 Authenticator"
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "申請變更 Email" 5 次
    Then 回應狀態碼應為 429

  Scenario: 未啟用 2FA：密碼正確即歸零，之後再錯從 1 開始
    Given 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 3 次
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200
    And 會員 "reentry@example.com" 的失敗次數應為 0
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 401
    And 回應不應要求等待
    And 會員 "reentry@example.com" 的失敗次數應為 1

  Scenario: 已啟用 2FA：密碼正確不歸零，避免用正確密碼反覆重置來無限猜第二因子
    Given 會員 "reentry@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 3 次
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200
    And 會員 "reentry@example.com" 的失敗次數應為 3
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應應要求等待 5 秒

  Scenario Outline: 累計第 100 次失敗停用密碼，敏感操作回 403
    Given "reentry@example.com" 帳號累計已連續失敗 99 次
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    When 會員 "reentry@example.com" 以正確密碼呼叫 "<操作>"
    Then 回應狀態碼應為 403
    And 以 Email "reentry@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 403

    Examples:
      | 操作               |
      | 改密碼             |
      | 登出所有裝置       |
      | 變更手機           |
      | 申請變更 Email     |
      | 綁定 Authenticator |
      | 寄出 Email 驗證碼  |

  Scenario Outline: 超過限流上限回 429 且類型為限流
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 15 次
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/too-many-requests"

    Examples:
      | 操作               |
      | 改密碼             |
      | 登出所有裝置       |
      | 變更手機           |
      | 申請變更 Email     |
      | 綁定 Authenticator |
      | 寄出 Email 驗證碼  |

  Scenario: 並行送出 10 次錯誤密碼，只會比對 4 次
    When 會員 "reentry@example.com" 並行以錯誤密碼呼叫 "登出所有裝置" 10 次
    Then 並行的回應中狀態碼 401 應有 4 次
    And 並行的回應中狀態碼 429 應有 6 次
    And 會員 "reentry@example.com" 的失敗次數應為 4

  Scenario: 重新輸入密碼的失敗與等待中被拒，都寫入登入紀錄（登入方式 reentry）
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "登出所有裝置" 4 次
    Then 會員 "reentry@example.com" 的登入紀錄中應有 4 筆失敗且原因為 "invalid-password" 登入方式為 "reentry" 的紀錄
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 會員 "reentry@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "backoff" 登入方式為 "reentry" 的紀錄

  Scenario: 重新輸入密碼成功不寫登入紀錄
    When 會員 "reentry@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 會員 "reentry@example.com" 的登入紀錄中應有 0 筆成功且登入方式為 "reentry" 的紀錄

  Scenario: 同一 IP 同時打登入與敏感操作，合計只比對 4 次
    When 對 "reentry@example.com" 並行以錯誤密碼呼叫登入與 "登出所有裝置" 各 5 次
    Then 並行的回應中狀態碼 401 應有 4 次
    And 並行的回應中狀態碼 429 應有 6 次
    And 會員 "reentry@example.com" 的失敗次數應為 4

  Scenario Outline: 停用後需要第二因子的敏感操作回 403
    Given 會員 "reentry@example.com" 的第二因子設定為 "兩者皆有"
    And "reentry@example.com" 帳號累計已連續失敗 99 次
    When 會員 "reentry@example.com" 以錯誤密碼呼叫 "<操作>" 1 次
    Then 回應狀態碼應為 403
    When 會員 "reentry@example.com" 以正確密碼呼叫 "<操作>"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

    Examples:
      | 操作              |
      | 關閉二階段驗證    |
      | 重新產生復原碼    |
      | 解除 Email 驗證碼 |
