Feature: Email 驗證碼作為第二因子
  身為會員
  我希望可以用寄到信箱的 6 碼驗證碼當第二因子，並與 Authenticator 並存
  以便沒有 Authenticator 也能啟用 2FA，或其中一個失效時還有另一個可用

  # 綁定：寄碼（需密碼）→ 輸入驗證碼啟用。寄碼與驗證碼規則（含登入第二步與管理操作）：
  #   - 每位會員每分鐘最多 1 封（429＋Retry-After，登入寄碼與管理寄碼共用同一個限制）、10 分鐘過期、新碼作廢舊碼、只存雜湊、單次使用
  #   - 綁定時錯誤不計入退避，但連錯 5 次作廢該碼；登入第二步與關閉／重新產生復原碼時的錯誤與其他第二因子共用失敗計數與退避
  # 復原碼：會員的第一種第二因子啟用時發 10 組；之後再綁另一種不再發（回空陣列）；兩種都解除才刪除復原碼並完全關閉 2FA
  # 登入：challenge 回應 methods 與 defaultMethod（有 Authenticator 預設 totp，否則 email-otp）；email-otp 須先呼叫登入寄碼端點；寄碼不消耗票證也不計失敗
  # 只綁 Email 驗證碼時，狀態回應 emailOtpOnly=true，介面須揭露信箱被盜的風險。
  # 時間：FakeTimeProvider；時間門檻測前後各一點（剛好整點因 FakeTimeProvider 精度不穩，不測）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "eotp@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "eotp@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  # ---------- 綁定 ----------

  Scenario: 寄出綁定用的驗證碼：信中含 6 碼與效期，資料庫只存雜湊
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 204
    And "eotp@example.com" 應收到 1 封主旨為 "二階段驗證碼" 的信
    And 該信內容應原樣包含 "10 分鐘"
    And 信中應有 6 碼驗證碼
    And 資料庫中該會員的 Email 驗證碼只存雜湊

  Scenario: 寄碼需要目前密碼，錯誤不寄信
    When 會員 "eotp@example.com" 以密碼 "Wrong-P@ssw0rd!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And "eotp@example.com" 應收到 0 封主旨為 "二階段驗證碼" 的信

  Scenario: 停權會員不能綁定
    Given 會員 "eotp@example.com" 已被停權
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And "eotp@example.com" 應收到 0 封主旨為 "二階段驗證碼" 的信

  Scenario: 輸入正確驗證碼才啟用，這是第一種第二因子，所以一次性取得 10 組復原碼並寄通知
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200
    And 回應應包含 10 組格式正確且不重複的復原碼
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "已綁定"、只綁 Email 驗證碼 "是"、剩餘 10 組復原碼
    And "eotp@example.com" 應收到 1 封主旨為 "已啟用 Email 二階段驗證" 的信
    And 該信內容不應包含任何復原碼

  Scenario: 驗證碼錯誤不啟用，也不計入退避
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 輸入 Email 驗證碼 "000000" 綁定
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 0 組復原碼
    And 會員 "eotp@example.com" 的失敗次數應為 0

  Scenario: 連續 5 次輸入錯誤驗證碼後，該碼作廢，連正確的也不能用，須重新寄碼
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "eotp@example.com" 連續 5 次輸入 Email 驗證碼 "000000" 綁定
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 400
    And 會員 "eotp@example.com" 的失敗次數應為 0
    When 時間經過 61 秒
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200

  Scenario: 錯 4 次還不會作廢，第 5 次輸入正確碼仍可綁定
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "eotp@example.com" 連續 4 次輸入 Email 驗證碼 "000000" 綁定
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200

  Scenario Outline: 驗證碼 10 分鐘內有效
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 時間經過 <秒> 秒
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒  | 狀態 |
      | 599 | 200  |
      | 601 | 400  |

  Scenario: 新碼作廢舊碼
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "eotp@example.com" 記下最近寄到的 Email 驗證碼為舊驗證碼
    And 時間經過 61 秒
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 輸入舊的 Email 驗證碼綁定
    Then 回應狀態碼應為 400
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200

  Scenario: 每分鐘最多 1 封，超過回 429 與 Retry-After，滿 1 分鐘後可再寄
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 時間經過 30 秒
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-otp-rate-limited"
    And 回應的 Retry-After 應為 30
    And "eotp@example.com" 應收到 1 封主旨為 "二階段驗證碼" 的信
    When 時間經過 31 秒
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 204
    And "eotp@example.com" 應收到 2 封主旨為 "二階段驗證碼" 的信

  Scenario Outline: 一分鐘的邊界：59 秒仍被擋，61 秒可再寄
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 時間經過 <秒> 秒
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒 | 狀態 |
      | 59 | 429  |
      | 61 | 204  |

  Scenario: 沒有寄過碼就輸入驗證碼
    When 會員 "eotp@example.com" 輸入 Email 驗證碼 "123456" 綁定
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"

  Scenario Outline: 驗證碼格式不合法
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 輸入 Email 驗證碼 "<碼>" 綁定
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

    Examples:
      | 碼      |
      | abcdef  |
      | 12345   |
      | 1234567 |

  Scenario: 已綁定時不能再寄綁定用驗證碼，也不能再輸入驗證碼綁定
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-already-enabled"
    When 會員 "eotp@example.com" 輸入 Email 驗證碼 "123456" 綁定
    Then 回應狀態碼應為 409

  Scenario: 已有 Authenticator 時再綁 Email 驗證碼，不再發新的復原碼，原有復原碼保留
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200
    And 回應的復原碼應為空
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "已綁定"、Email 驗證碼 "已綁定"、只綁 Email 驗證碼 "否"、剩餘 10 組復原碼

  Scenario: 已有 Email 驗證碼時再綁 Authenticator，不再發新的復原碼
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "eotp@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200
    And 回應的復原碼應為空
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "已綁定"、Email 驗證碼 "已綁定"、只綁 Email 驗證碼 "否"、剩餘 10 組復原碼

  Scenario Outline: 未登入回 401、第三方 Bearer 回 403
    When 匿名使用者呼叫 "<端點>"
    Then 回應狀態碼應為 401
    When 會員 "eotp@example.com" 改以含 "<範疇>" 範疇的 Bearer Token 呼叫 "<端點>"
    Then 回應狀態碼應為 403

    Examples:
      | 端點                                              | 範疇    |
      | POST /api/v1/member/two-factor/email-otp/send     | profile |
      | POST /api/v1/member/two-factor/email-otp/enable   | openid  |
      | POST /api/v1/member/two-factor/email-otp/disable  | profile |

  # ---------- 驗證用途（關閉、重新產生復原碼）與解除 ----------

  Scenario: 未綁定 Email 驗證碼時不能寄驗證用驗證碼
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-not-enabled"

  Scenario: 只綁 Email 驗證碼：用 Email 驗證碼解除後，2FA 完全關閉，復原碼一併刪除
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "解除 Email 驗證碼"
    Then 回應狀態碼應為 204
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 0 組復原碼
    And "eotp@example.com" 應收到 1 封主旨為 "已關閉二階段驗證" 的信
    And 資料庫中該會員應有 0 筆復原碼

  Scenario: 最後一種因子解除後，先前取得的登入票證失效；重新綁定發新的復原碼，舊復原碼不能用
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "解除 Email 驗證碼"
    When 時間經過 61 秒
    And 會員 "eotp@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 401
    Given 會員 "eotp@example.com" 記下目前的復原碼為舊復原碼
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    Then 回應應包含 10 組格式正確且不重複的復原碼
    And 資料庫中該會員應有 10 筆復原碼
    And 新的復原碼與舊復原碼沒有任何重複

  Scenario: 兩種都綁：用復原碼解除 Email 驗證碼，Authenticator 與其餘復原碼保留
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼 "解除 Email 驗證碼"
    Then 回應狀態碼應為 204
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "已綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 9 組復原碼
    And "eotp@example.com" 應收到 1 封主旨為 "已關閉 Email 二階段驗證" 的信

  Scenario: 兩種都綁：用 Email 驗證碼解除 Authenticator，Email 驗證碼與復原碼保留
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "關閉 Authenticator"
    Then 回應狀態碼應為 204
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "已綁定"、只綁 Email 驗證碼 "是"、剩餘 10 組復原碼
    And "eotp@example.com" 應收到 1 封主旨為 "已關閉 Authenticator 二階段驗證" 的信

  Scenario: 只綁 Email 驗證碼時不能關閉 Authenticator，只綁 Authenticator 時不能解除 Email 驗證碼
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "關閉 Authenticator"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-not-enabled"

  Scenario: 只綁 Authenticator 時解除 Email 驗證碼回 409
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼 "解除 Email 驗證碼"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-not-enabled"

  Scenario: 用 Email 驗證碼重新產生復原碼，驗證碼單次使用
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "重新產生復原碼"
    Then 回應狀態碼應為 200
    And 回應應包含 10 組格式正確且不重複的復原碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "重新產生復原碼"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"

  Scenario: Email 驗證碼未綁定時，即使收到綁定用的驗證碼也不能當第二因子
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "重新產生復原碼"
    Then 回應狀態碼應為 400
    And 會員 "eotp@example.com" 的失敗次數應為 1

  Scenario Outline: 驗證用驗證碼 10 分鐘內有效
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    And 時間經過 <秒> 秒
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "重新產生復原碼"
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒  | 狀態 |
      | 599 | 200  |
      | 601 | 400  |

  Scenario: 驗證用驗證碼錯誤與其他第二因子共用失敗計數與退避
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與 Email 驗證碼 "000000" "解除 Email 驗證碼"
    Then 回應狀態碼應為 400
    And 會員 "eotp@example.com" 的失敗次數應為 1
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與 Email 驗證碼 "000000" "解除 Email 驗證碼" 連續 3 次
    Then 回應應要求等待 5 秒
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與最近寄到的 Email 驗證碼 "解除 Email 驗證碼"
    Then 回應狀態碼應為 429

  Scenario: 同時提供兩種第二因子是格式錯誤，不計失敗
    Given 會員 "eotp@example.com" 已啟用 Authenticator
    And 會員 "eotp@example.com" 已綁定 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 同時提供 Authenticator 驗證碼與 Email 驗證碼 "123456"
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤
    And 會員 "eotp@example.com" 的失敗次數應為 0

  Scenario: 登入寄碼與管理寄碼共用每分鐘 1 封的限制
    Given 會員 "eotp@example.com" 已綁定 Email 驗證碼
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "驗證" 用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-otp-rate-limited"

  # ---------- 登入第二步 ----------

  # 信件數是設定時綁定 Email 驗證碼寄出的那 1 封；登入第一步不應再自動寄。
  Scenario Outline: 登入挑戰回應列出可用方式與預設方式，不會自動寄信
    Given 會員 "eotp@example.com" 的第二因子設定為 "<設定>"
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    And 回應的可用方式應為 "<方式>"，預設方式為 "<預設>"
    And "eotp@example.com" 應收到 <信件數> 封主旨為 "二階段驗證碼" 的信

    Examples:
      | 設定              | 方式                         | 預設      | 信件數 |
      | 只有 Authenticator | totp,recovery-code           | totp      | 0      |
      | 只有 Email         | email-otp,recovery-code      | email-otp | 1      |
      | 兩者皆有           | totp,email-otp,recovery-code | totp      | 1      |

  Scenario: 兩者皆有時可切換為 Email 驗證碼登入
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie

  Scenario: 解除 Authenticator 後，仍可用 Email 驗證碼登入，挑戰回應只列 Email 驗證碼
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼 "關閉 Authenticator"
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    And 回應的可用方式應為 "email-otp,recovery-code"，預設方式為 "email-otp"
    When 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 200

  Scenario: 解除 Email 驗證碼後，仍可用 Authenticator 登入，挑戰回應只列 Authenticator
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼 "解除 Email 驗證碼"
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    And 回應的可用方式應為 "totp,recovery-code"，預設方式為 "totp"
    When 會員 "eotp@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200

  Scenario: 用 Email 驗證碼完成登入：寄碼不消耗票證，成功後建立 Session
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    # 2 封＝綁定時的 1 封＋登入寄的 1 封
    When 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 204
    And "eotp@example.com" 應收到 2 封主旨為 "二階段驗證碼" 的信
    And 資料庫中該會員的 Email 驗證碼只存雜湊
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie
    And 會員 "eotp@example.com" 的登入紀錄中應有 1 筆成功且登入方式為 "two-factor" 的紀錄
    And 會員 "eotp@example.com" 的失敗次數應為 0

  Scenario: 兩者皆有時 Authenticator 驗證碼照常可用
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200

  Scenario: 登入時 Email 驗證碼錯誤：400、票證仍可用、計入失敗次數
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    When 會員 "eotp@example.com" 以票證與 Email 驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "eotp@example.com" 的失敗次數應為 1
    And 會員 "eotp@example.com" 的登入紀錄中應有 1 筆失敗且原因為 "invalid-second-factor" 登入方式為 "two-factor" 的紀錄
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 200
    And 會員 "eotp@example.com" 的失敗次數應為 0

  Scenario: 沒有寄碼就輸入 Email 驗證碼，視為錯誤並計入失敗
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 以票證與 Email 驗證碼 "123456" 完成登入
    Then 回應狀態碼應為 400
    And 會員 "eotp@example.com" 的失敗次數應為 1

  Scenario: Email 驗證碼連錯 4 次須等待，等待中連正確的也被擋
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 會員 "eotp@example.com" 以最新票證連續 3 次輸入錯誤 Email 驗證碼
    When 會員 "eotp@example.com" 以票證與 Email 驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒
    And 會員 "eotp@example.com" 的登入紀錄中應有 4 筆失敗且原因為 "invalid-second-factor" 登入方式為 "two-factor" 的紀錄
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 429

  Scenario: Authenticator 與 Email 驗證碼的錯誤共用同一組退避
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 以最新票證連續 2 次輸入錯誤驗證碼
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 會員 "eotp@example.com" 以最新票證連續 1 次輸入錯誤 Email 驗證碼
    When 會員 "eotp@example.com" 以票證與 Email 驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒

  Scenario: 只綁 Email 驗證碼時，Authenticator 驗證碼格式的輸入是錯誤並計數
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 以票證與驗證碼 "123456" 完成登入
    Then 回應狀態碼應為 400
    And 會員 "eotp@example.com" 的失敗次數應為 1

  Scenario: 只綁 Email 驗證碼時，復原碼照樣可以登入
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 200

  Scenario: 登入用驗證碼單次使用
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 400

  Scenario: 登入寄碼：每分鐘 1 封，新碼作廢舊碼
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 會員 "eotp@example.com" 記下最近寄到的 Email 驗證碼為舊驗證碼
    And 時間經過 30 秒
    When 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 回應應帶有 Retry-After 標頭
    When 時間經過 31 秒
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 204
    When 會員 "eotp@example.com" 以票證與舊的 Email 驗證碼完成登入
    Then 回應狀態碼應為 400
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 200

  Scenario Outline: 登入用驗證碼 10 分鐘內有效（票證只有 5 分鐘，所以中途重新輸入密碼取得新票證）
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Email"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    And 時間經過 400 秒
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 時間經過 <秒> 秒
    When 會員 "eotp@example.com" 以票證與最近寄到的 Email 驗證碼完成登入
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒  | 狀態 |
      | 198 | 200  |
      | 201 | 400  |

  Scenario: 登入寄碼：票證無效回 401
    When 使用者以票證 "no-such-challenge" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 401

  Scenario: 登入寄碼：未綁定 Email 驗證碼回 409，不寄信
    Given 會員 "eotp@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-not-enabled"
    And "eotp@example.com" 應收到 0 封主旨為 "二階段驗證碼" 的信

  Scenario: 登入寄碼：退避等待中回 429
    Given 會員 "eotp@example.com" 的第二因子設定為 "兩者皆有"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "eotp@example.com" 以最新票證連續 4 次輸入錯誤驗證碼
    When 會員 "eotp@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario: 缺少票證
    When 使用者以票證 "" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

  # #176：確認請求在綁定提交前已讀到有效權杖，仍不得在綁定作廢權杖後把 Email 改掉。
  Scenario: 綁定 Email 驗證碼與確認 Email 變更並行時，已作廢的變更權杖不得生效
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "eotp-new@example.com"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 鎖住會員 "eotp@example.com" 的變更權杖列後依序送出"綁定 Email 驗證碼"與確認 Email 變更並放鎖
    Then 並行的"綁定 Email 驗證碼"應回應 200，確認 Email 變更應回應 410
    And 會員 "eotp@example.com" 目前的登入 Email 仍為 "eotp@example.com"
    And "eotp@example.com" 應收到 0 封主旨為 "您的登入 Email 已變更" 的信
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "已綁定"、只綁 Email 驗證碼 "是"、剩餘 10 組復原碼

  # #176：確認 Email 變更先完成時，並行的綁定不得使用寄到舊信箱的驗證碼，也不得互鎖。
  Scenario: 確認 Email 變更先完成時，並行綁定 Email 驗證碼不得使用舊信箱驗證碼且不得互鎖
    Given 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "eotp-new@example.com"
    And 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 鎖住會員 "eotp@example.com" 的會員列後依序送出確認 Email 變更與"綁定 Email 驗證碼"並放鎖
    Then 並行的"綁定 Email 驗證碼"應回應 400，確認 Email 變更應回應 200
    And 會員 "eotp@example.com" 目前的登入 Email 應為 "eotp-new@example.com"
    And 會員 "eotp@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 0 組復原碼
