Feature: 登入時的二階段驗證挑戰
  身為已啟用二階段驗證的會員
  我希望密碼通過後還要通過第二因子才能登入
  以便密碼外洩時帳號仍然安全

  # 流程：POST login（密碼）→ 已啟用 2FA 回 202 與待驗證票證（不建 Session、不發 Cookie、不寫成功的登入紀錄）
  #       → POST login/two-factor（票證＋TOTP 碼或復原碼）→ 成功才建立 Session 並發 Cookie。
  # 票證：5 分鐘有效、成功使用一次後作廢、綁定會員與當初的 returnUrl；新票證發出時，該會員先前未使用的票證作廢。
  # 失敗計數：以會員為單位，與密碼失敗共用（重新輸入密碼不歸零）；第 4 次起依指數退避，等待中回 429（不比對第二因子），見 login-backoff.md；第二因子成功後歸零。
  # 登入紀錄：第二步的成功與失敗都記錄，登入方式為 two-factor；失敗原因為 invalid-second-factor 或 password-disabled。
  # 復原碼用過即作廢（#73 留下的驗證項目）。
  # OAuth 授權流程如何銜接 2FA 留給 #77；信任裝置免第二因子留給 #76。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "login-tfa@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "login-tfa@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "login-tfa@example.com" 已啟用 Authenticator

  Scenario: 密碼正確但已啟用 2FA：回 202 與票證，不建立 Session、不發 Cookie
    Given 記下會員 "login-tfa@example.com" 目前的 Session 數量與登入紀錄數量
    When 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    And 回應應為 2FA 挑戰，含票證、5 分鐘效期與 totp、recovery-code 兩種方式
    And 回應不應發放 Session Cookie
    And 會員 "login-tfa@example.com" 的 Session 數量應與記下的相同
    And 會員 "login-tfa@example.com" 的失敗次數應為 0
    And 會員 "login-tfa@example.com" 的登入紀錄數量應與記下的相同

  Scenario: 未啟用 2FA 的會員仍然直接登入
    Given 系統有一名狀態為 "Active" 的會員 "login-plain@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "login-plain@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie

  Scenario: 第二步正確的 Authenticator 驗證碼：登入成功、發 Cookie、紀錄為 two-factor
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie
    And 該 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 會員 "login-tfa@example.com" 的登入紀錄中應有 1 筆成功且登入方式為 "two-factor" 的紀錄

  Scenario: 回跳目標在兩步之間保持不變
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "/devices" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應的回跳目標應為 "/devices"

  Scenario: 票證只能成功使用一次
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    When 時間經過 30 秒
    And 會員 "login-tfa@example.com" 再次以同一張票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"

  Scenario Outline: 票證 5 分鐘內有效，過期須重新輸入密碼
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 時間經過 <秒> 秒
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒  | 狀態 |
      | 299 | 200  |
      | 301 | 401  |

  Scenario: 新票證發出後，舊票證作廢
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 記下目前的票證為舊票證
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以舊票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200

  Scenario: 第二步驗證碼錯誤：400、票證仍可再試、計入失敗次數、不建立 Session
    Given 記下會員 "login-tfa@example.com" 目前的 Session 數量與登入紀錄數量
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 回應不應發放 Session Cookie
    And 會員 "login-tfa@example.com" 的失敗次數應為 1
    And 會員 "login-tfa@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "invalid-second-factor" 登入方式為 "two-factor" 的紀錄
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 會員 "login-tfa@example.com" 的失敗次數應為 0

  Scenario: 同一個時間區間的驗證碼不可重複登入
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"

  Scenario: 第二因子連續錯誤要求等待，等待中連正確的碼也被擋，期滿後可登入
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 以最新票證連續 3 次輸入錯誤驗證碼
    When 會員 "login-tfa@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "login-tfa@example.com" 的登入紀錄中應有 4 筆失敗且原因為 "invalid-second-factor" 登入方式為 "two-factor" 的紀錄
    And 會員 "login-tfa@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "backoff" 登入方式為 "two-factor" 的紀錄
    And 以 Email "login-tfa@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 429
    When 時間經過 30 秒
    And 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 會員 "login-tfa@example.com" 的失敗次數應為 0

  Scenario: 第一步密碼正確不會讓第二因子的失敗次數歸零
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 以最新票證連續 2 次輸入錯誤驗證碼
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 會員 "login-tfa@example.com" 的失敗次數應為 2
    When 會員 "login-tfa@example.com" 以最新票證連續 2 次輸入錯誤驗證碼
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 429

  Scenario: 密碼失敗與第二因子失敗共用同一組退避
    Given 會員 "login-tfa@example.com" 以錯誤密碼連續 3 次登入第一步
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒

  Scenario: 用復原碼登入成功，該復原碼作廢，其餘可用
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 200
    And 會員 "login-tfa@example.com" 的登入紀錄中應有 1 筆成功且登入方式為 "two-factor" 的紀錄
    And 會員 "login-tfa@example.com" 的二階段驗證狀態應為已啟用且剩餘 9 組復原碼
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    When 會員 "login-tfa@example.com" 以票證與第 2 組復原碼完成登入
    Then 回應狀態碼應為 200
    And 會員 "login-tfa@example.com" 的二階段驗證狀態應為已啟用且剩餘 8 組復原碼

  Scenario Outline: 復原碼不分大小寫、可省略連字號、容許前後空白
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與<變形>的第 3 組復原碼完成登入
    Then 回應狀態碼應為 200

    Examples:
      | 變形       |
      | 小寫       |
      | 去掉連字號 |
      | 前後有空白 |

  Scenario Outline: 票證不是登入票證（其他用途的權杖），且不影響失敗計數
    Given 會員 "login-tfa@example.com" 有一個尚未使用的 "<用途>" 權杖 "other-purpose-token-<序號>"
    When 使用者以票證 "other-purpose-token-<序號>" 與驗證碼 "123456" 完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"
    And 會員 "login-tfa@example.com" 的失敗次數應為 0

    Examples:
      | 用途     | 序號 |
      | 註冊驗證 | 1    |
      | 密碼重設 | 2    |

  Scenario: 不存在的票證
    When 使用者以票證 "no-such-challenge" 與驗證碼 "123456" 完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"

  Scenario: 取得票證後會員關閉了 2FA，票證失效；之後重新啟用，舊票證仍然無效
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"
    When 時間經過 30 秒
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    And 會員 "login-tfa@example.com" 輸入 Authenticator 目前的驗證碼啟用
    And 時間經過 30 秒
    And 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401

  Scenario: 取得票證後會員被停權，票證失效
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "login-tfa@example.com" 已被停權
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"
    And 會員 "login-tfa@example.com" 的失敗次數應為 0

  Scenario Outline: 第二步欄位不合法
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證完成登入，驗證碼為 "<碼>"，復原碼為 "<復原碼>"
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤
    And 會員 "login-tfa@example.com" 的失敗次數應為 0

    Examples:
      | 碼     | 復原碼      |
      |        |             |
      | 123456 | AAAAA-BBBBB |
      | 12345  |             |
      | abcdef |             |
      |        | bad_code!   |

  Scenario: 停權會員即使已啟用 2FA，第一步回 403，不發票證
    Given 會員 "login-tfa@example.com" 已被停權
    When 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 403
    And 回應不應發放 Session Cookie

  Scenario: 等待中的第一步回 429，不發票證
    Given 會員 "login-tfa@example.com" 以錯誤密碼連續 4 次登入第一步
    When 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應不應發放 Session Cookie

  Scenario: 第一步密碼錯誤仍回 401 並計入失敗，不發票證
    When 會員 "login-tfa@example.com" 以密碼 "Wrong-P@ssw0rd!" 登入第一步
    Then 回應狀態碼應為 401
    And 會員 "login-tfa@example.com" 的失敗次數應為 1

  Scenario: 用手機號碼登入同樣需要第二因子
    Given 會員 "login-tfa@example.com" 已綁定手機 "0912345678"
    When 會員 "login-tfa@example.com" 以手機 "0912345678" 與密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie

  Scenario: 第二步不接受新的回跳目標，沿用第一步的
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "/devices" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼並帶回跳目標 "/evil" 完成登入
    Then 回應狀態碼應為 200
    And 回應的回跳目標應為 "/devices"

  Scenario: 用復原碼登入成功後寄通知信，內容含剩餘組數，不含復原碼
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 200
    And "login-tfa@example.com" 應收到 1 封主旨為 "已使用復原碼登入" 的信
    And 該信內容應原樣包含 "剩餘 9 組"
    And 該信內容不應包含會員 "login-tfa@example.com" 的第 1 組復原碼

  Scenario: 用 Authenticator 驗證碼登入不寄復原碼通知
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then "login-tfa@example.com" 應收到 0 封主旨為 "已使用復原碼登入" 的信

  Scenario: 新位置通知在第二步成功後才寄：只做第一步不寄，完成兩步才寄
    Given 地理位置資料庫對 IP "198.51.100.102" 的查詢結果為國家 "JP"、城市 "Tokyo"
    And 會員 "login-tfa@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入（兩步登入測試）
    When 會員 "login-tfa@example.com" 從 IP "198.51.100.102" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then "login-tfa@example.com" 應收到 0 封主旨為 "新位置登入通知" 的信
    When 會員 "login-tfa@example.com" 從 IP "198.51.100.102" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And "login-tfa@example.com" 應收到 1 封主旨為 "新位置登入通知" 的信
    And 該信內容應原樣包含 "Tokyo"

  Scenario: 缺少票證
    When 使用者以票證 "" 與驗證碼 "123456" 完成登入
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

  Scenario: 並行送出 10 次錯誤的第二因子，只會比對 4 次，其餘直接被拒
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以同一張票證並行送出 10 次錯誤的驗證碼完成登入
    Then 並行的回應中狀態碼 400 應有 4 次
    And 並行的回應中狀態碼 429 應有 6 次
    And 會員 "login-tfa@example.com" 的失敗次數應為 4

  Scenario: 第二因子累計第 100 次失敗即停用密碼登入，待驗證票證作廢
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And "login-tfa@example.com" 帳號累計已連續失敗 99 次
    When 會員 "login-tfa@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    When 會員 "login-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"

  Scenario: 多個 IP 並行送出同一張票證，也不能超過帳號累計上限
    Given 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And "login-tfa@example.com" 帳號累計已連續失敗 95 次
    When 會員 "login-tfa@example.com" 以同一張票證從 10 個不同 IP 並行送出錯誤的驗證碼完成登入
    Then 並行的回應中狀態碼 400 應有 4 次
    And 並行的回應中狀態碼 403 應有 1 次
    And 並行的回應中狀態碼 401 應有 5 次
    And "login-tfa@example.com" 的帳號累計失敗次數應為 100
