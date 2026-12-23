Feature: 登入失敗指數退避與帳號累計停用
  身為會員
  我希望打錯密碼只需短暫等待，別人亂猜也不會把我鎖在門外
  同時讓大量猜測密碼的行為無利可圖

  # 規格：docs/specs/login-backoff.md（#112），取代原本的「連續 5 次鎖 15 分鐘」。
  # 退避（帳號＋來源 IP）：第 4 次失敗後等 5 秒、第 5 次 30 秒、第 6 次起每次 5 分鐘；成功或閒置 24 小時歸零。
  # 帳號累計（跨 IP）：連續失敗滿 100 次停用密碼登入直到重設密碼。「失敗次數」指帳號累計。
  # 「已連續失敗 N 次且等待期已過」指實際送出 N 次錯誤密碼，每次把時鐘推進到可再試；「等待 0 秒」指回應不要求等待。
  # 「帳號累計已連續失敗 N 次」直接寫入資料庫：N 是絕對值（不是再加 N 次），不推進時鐘、不動任何 IP 的退避。
  # 未指明 IP 的請求一律來自同一個 IP。每個情境單一 IP 的請求不超過限流上限（每分鐘 15 次）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "backoff@example.com"，密碼為 "P@ssw0rd2026!"

  Scenario: 前 3 次失敗不需等待
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 3 次
    Then 每次回應狀態碼皆為 401
    And 每次回應皆不應要求等待
    And 以 Email "backoff@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 200

  Scenario Outline: 第 4、5、6、7 次失敗後依序要求等待，期滿前一秒仍被拒，期滿即可再試
    Given "backoff@example.com" 已連續失敗 <先前> 次且等待期已過
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
    And 回應應要求等待 <秒> 秒
    When 時間經過 <前一秒> 秒
    And 以 Email "backoff@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應應要求等待 1 秒
    And 回應不應發放 Session Cookie
    When 時間經過 1 秒
    And 以 Email "backoff@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200

    Examples:
      | 先前 | 秒  | 前一秒 |
      | 3    | 5   | 4      |
      | 4    | 30  | 29     |
      | 5    | 300 | 299    |
      | 6    | 300 | 299    |

  Scenario: 等待中的請求不比對密碼、不計次、不延長等待
    Given "backoff@example.com" 已連續失敗 3 次且等待期已過
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    And 時間經過 3 秒
    And 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 2 秒
    And 會員 "backoff@example.com" 的失敗次數應為 4
    And 會員 "backoff@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "backoff" 登入方式為 "password" 的紀錄
    When 時間經過 2 秒
    And 以 Email "backoff@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200

  Scenario: 退避依來源 IP 分開計算，他人亂猜不影響本人
    Given 從 IP "203.0.113.101" 以錯誤密碼登入 "backoff@example.com" 4 次
    When 從 IP "203.0.113.101" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 429
    When 從 IP "203.0.113.102" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 200
    # 其他 IP 的成功不解除原 IP 的退避
    When 從 IP "203.0.113.101" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 429

  Scenario: 成功登入後該 IP 重新從 0 計算
    Given "backoff@example.com" 已連續失敗 5 次且等待期已過
    When 以 Email "backoff@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200
    And 會員 "backoff@example.com" 的失敗次數應為 0
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 3 次
    Then 每次回應皆不應要求等待

  Scenario Outline: 閒置滿 24 小時退避歸零，但帳號累計不歸零
    Given "backoff@example.com" 已連續失敗 5 次且等待期已過
    When 時間經過 <分鐘> 分鐘
    And 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
    And 回應應要求等待 <秒> 秒
    And 會員 "backoff@example.com" 的失敗次數應為 6

    # 「等待期已過」本身會讓時間前進 30 秒，故 1438 分鐘仍未滿 24 小時
    Examples:
      | 分鐘 | 秒  |
      | 1438 | 300 |
      | 1440 | 0   |

  Scenario: 手機號碼與 Email 共用同一個會員的計數
    Given 會員 "backoff@example.com" 有已驗證的手機 "0912000112"
    And 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 4 次
    When 以手機 "0912000112" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429

  Scenario: 不存在的 Email 與存在的會員回應完全相同
    When 分別以 "backoff@example.com" 與不存在的 "nobody-112@example.com" 執行相同的登入嘗試序列
      | 密碼            | 之後經過秒數 |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 5            |
      | Wrong-P@ssw0rd! | 30           |
      | Wrong-P@ssw0rd! | 0            |
    Then 兩組回應的狀態碼、標頭與內容逐筆相同

  Scenario: 累計第 100 次失敗即停用密碼登入，之後正確密碼也被拒
    Given "backoff@example.com" 帳號累計已連續失敗 99 次
    When 從 IP "203.0.113.103" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    When 時間經過 1500 分鐘
    And 從 IP "203.0.113.104" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    And 回應不應發放 Session Cookie
    And 會員 "backoff@example.com" 的失敗次數應為 100
    And 會員 "backoff@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "password-disabled" 登入方式為 "password" 的紀錄

  Scenario: 第 99 次失敗尚不停用，成功登入後累計歸零
    Given "backoff@example.com" 帳號累計已連續失敗 98 次
    When 從 IP "203.0.113.105" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 401
    When 從 IP "203.0.113.105" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 200
    And 會員 "backoff@example.com" 的失敗次數應為 0

  Scenario: 不存在的 Email 累計滿 100 次同樣回停用
    Given "ghost-112@example.com" 帳號累計已連續失敗 99 次
    When 以 Email "ghost-112@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

  Scenario Outline: 以手機號碼探測得不到帳號是否存在
    Given 會員 "backoff@example.com" 有已驗證的手機 "0912000113"
    And 會員 "backoff@example.com" 填寫過但未驗證的手機 "<未驗證>"
    When 分別以 "0912000113" 與不存在的 "<比較對象>" 執行相同的登入嘗試序列
      | 密碼            | 之後經過秒數 |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
      | Wrong-P@ssw0rd! | 0            |
    Then 兩組回應的狀態碼、標頭與內容逐筆相同

    Examples:
      | 未驗證     | 比較對象   |
      | 0922000114 | 0933000115 |
      | 0922000116 | 0922000116 |

  Scenario Outline: 不論帳號是否存在、有沒有密碼，每次比對都恰好做一次密碼雜湊驗證
    Given 系統有一名沒有密碼的會員 "social-only@example.com"
    When 以 Email "<帳號>" 與密碼 "Wrong-P@ssw0rd!" 登入 3 次
    Then 每次回應狀態碼皆為 401
    And 密碼雜湊驗證次數應為 3

    Examples:
      | 帳號                    |
      | backoff@example.com     |
      | nobody-hash@example.com |
      | social-only@example.com |

  Scenario: 跨 IP 的失敗會累加到帳號累計
    Given 從 IP "203.0.113.111" 以錯誤密碼登入 "backoff@example.com" 3 次
    And 從 IP "203.0.113.112" 以錯誤密碼登入 "backoff@example.com" 3 次
    And 從 IP "203.0.113.113" 以錯誤密碼登入 "backoff@example.com" 3 次
    Then 會員 "backoff@example.com" 的失敗次數應為 9

  Scenario: 偽造 X-Forwarded-For 無法規避退避（連線來源不受信任）
    Given 連線來源為不受信任的位址
    When 每次帶不同的 X-Forwarded-For 以錯誤密碼登入 "backoff@example.com" 4 次
    And 再帶另一個 X-Forwarded-For 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario: 偽造 X-Forwarded-For 無法規避退避（受信任代理轉送，最左側偽造）
    When 經代理由客戶端 IP "203.0.113.114" 以錯誤密碼登入 "backoff@example.com" 4 次，每次在最左側加不同偽造位址
    And 經代理由客戶端 IP "203.0.113.114" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"，最左側再加另一個偽造位址
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario Outline: 來源 IP 的合併方式
    Given 從 IP "<失敗來源>" 以錯誤密碼登入 "backoff@example.com" 4 次
    When 從 IP "<再試來源>" 以密碼 "P@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 失敗來源            | 再試來源               | 狀態 |
      | 2001:db8:112:1::1   | 2001:db8:112:1:ffff::9 | 429  |
      | 2001:db8:112:2::1   | 2001:db8:112:3::1      | 200  |
      | ::ffff:203.0.113.115 | 203.0.113.115          | 429  |
      | 203.0.113.116       | 203.0.113.117          | 200  |

  Scenario: 停用的那一刻寄一封通知信，之後的嘗試不再寄
    Given "backoff@example.com" 帳號累計已連續失敗 99 次
    When 從 IP "203.0.113.118" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    And 從 IP "203.0.113.119" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    Then "backoff@example.com" 應收到 1 封主旨為 "密碼登入已停用通知" 的信

  Scenario: 不存在的帳號被停用不寄信
    Given "ghost-mail@example.com" 帳號累計已連續失敗 99 次
    When 以 Email "ghost-mail@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 403
    And "ghost-mail@example.com" 應收到 0 封主旨為 "密碼登入已停用通知" 的信

  Scenario: 停用不影響既有的 Session
    Given 會員 "backoff@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And "backoff@example.com" 帳號累計已連續失敗 99 次
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 403
    And 會員 "backoff@example.com" 的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 註冊前就被打到停用的 Email，註冊後仍可登入
    Given "later-112@example.com" 帳號累計已連續失敗 99 次
    And 以 Email "later-112@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入應回應 403
    And 系統有一名狀態為 "Active" 的會員 "later-112@example.com"，密碼為 "P@ssw0rd2026!"
    Then 以 Email "later-112@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 200

  Scenario: 重設密碼解除停用並清除所有 IP 的退避
    Given 從 IP "203.0.113.106" 以錯誤密碼登入 "backoff@example.com" 4 次
    And "backoff@example.com" 帳號累計已連續失敗 99 次
    And 從 IP "203.0.113.107" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    When 會員 "backoff@example.com" 透過忘記密碼流程將密碼重設為 "N3wP@ssw0rd2026!"
    And 從 IP "203.0.113.106" 以密碼 "N3wP@ssw0rd2026!" 登入 "backoff@example.com"
    Then 回應狀態碼應為 200
    And 會員 "backoff@example.com" 的失敗次數應為 0

  Scenario Outline: 同一 IP 由 0 次並行 10 次錯誤密碼，只比對 4 次
    When 並行以錯誤密碼登入 "<帳號>" 10 次
    Then 並行的回應中狀態碼 401 應有 4 次
    And 並行的回應中狀態碼 429 應有 6 次
    And "<帳號>" 的帳號累計失敗次數應為 4

    Examples:
      | 帳號                     |
      | backoff@example.com      |
      | ghost-first@example.com  |

  Scenario: 多個 IP 並行時的登入紀錄
    Given "backoff@example.com" 帳號累計已連續失敗 95 次
    When 從 10 個不同 IP 並行以錯誤密碼登入 "backoff@example.com"
    Then 會員 "backoff@example.com" 的登入紀錄中應有 5 筆失敗且原因為 "invalid-password" 登入方式為 "password" 的紀錄
    And 會員 "backoff@example.com" 的登入紀錄中應有 5 筆失敗且原因為 "password-disabled" 登入方式為 "password" 的紀錄

  Scenario Outline: 多個 IP 並行送出也不能超過帳號累計上限
    Given "<帳號>" 帳號累計已連續失敗 95 次
    When 從 10 個不同 IP 並行以錯誤密碼登入 "<帳號>"
    Then 並行的回應中狀態碼 401 應有 4 次
    And 並行的回應中狀態碼 403 應有 6 次
    And "<帳號>" 的帳號累計失敗次數應為 100

    Examples:
      | 帳號                     |
      | backoff@example.com      |
      | ghost-race@example.com   |

  Scenario: 退避與 IP 限流以錯誤類型區分
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入 15 次
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    When 以 Email "backoff@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/too-many-requests"
