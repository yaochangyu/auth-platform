Feature: 變更登入 Email
  身為會員
  我希望在輸入密碼並驗證新信箱後變更登入 Email
  以便換信箱時不必重新註冊，也避免他人在我的登入狀態下偷換信箱

  # 流程：已登入會員輸入目前密碼與新 Email → 系統寄確認信到「新 Email」→ 會員點信中連結（權杖即憑證，確認端點不需登入）→ 才生效。
  # 確認前：登入 Email、Session 都不變。確認後：登入 Email 換成新 Email，舊 Email 不能再登入，並寄通知信到「舊 Email」；既有 Session 不撤銷。
  # 冷卻 60 秒；權杖 24 小時、單次有效；同一會員重新申請時，舊的變更權杖作廢。
  # 衝突規則：新 Email 已被任何會員（不論狀態）使用，申請時回 409；確認當下再檢查一次（防止申請後被搶先使用）。
  # Email 比對不分大小寫（與註冊一致）；只改大小寫視為相同，回 400。
  # 已啟用 2FA 時另須第二因子，情境見 EmailChangeTwoFactor.feature。
  # 安全收斂：改密碼、重設密碼、登出所有裝置會作廢該會員待確認的 Email 變更權杖；變更確認成功會作廢該會員未使用的重設密碼權杖（舊信箱可能已被盜）。
  # 輸錯密碼的退避與限流見 PasswordReentryBackoff.feature（#79）。
  # 冷卻以「最近一次成功申請」起算，< 60 秒算冷卻中（與忘記密碼一致）；權杖 ExpiresAt < 現在 才算過期（邊界以 ExpiresAt < 現在 判斷，與驗證信一致；剛好 86400 秒受時間精度影響不納入測試）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "old-mail@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "old-mail@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 申請變更成功，寄確認信到新 Email，但尚未生效
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "new-mail@example.com"
    Then 回應狀態碼應為 202
    And "new-mail@example.com" 應收到 1 封主旨為 "請確認您的新 Email" 的信
    And "old-mail@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"
    And 以 Email "new-mail@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 401
    And 會員 "old-mail@example.com" 的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 密碼錯誤不寄信
    When 會員 "old-mail@example.com" 以密碼 "Wrong-P@ssw0rd!" 申請將 Email 變更為 "new-wrongpw@example.com"
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And "new-wrongpw@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario Outline: 新 Email 已被任何狀態的會員使用時回明確的 409，不寄信
    Given 系統有一名狀態為 "<狀態>" 的會員 "taken-<代號>@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "taken-<代號>@example.com"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-in-use"
    And "taken-<代號>@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

    Examples:
      | 代號      | 狀態      |
      | active    | Active    |
      | pending   | Pending   |
      | suspended | Suspended |

  Scenario: 新 Email 與目前 Email 相同
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "old-mail@example.com"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-unchanged"

  Scenario Outline: 新 Email 格式不合法
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 <新 Email>
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

    Examples:
      | 新 Email                       |
      | "not-an-email"                 |
      | ""                             |
      | " padded@example.com"          |
      | "padded2@example.com "         |
      | 255 個字元的 Email             |

  Scenario: 新 Email 剛好 254 個字元可以申請
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 254 個字元的 Email
    Then 回應狀態碼應為 202

  Scenario: 停權會員不能申請變更
    Given 會員 "old-mail@example.com" 已被停權
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "susp-req@example.com"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And "susp-req@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 密碼輸錯不吃掉冷卻，之後用正確密碼仍可申請
    Given 會員 "old-mail@example.com" 以密碼 "Wrong-P@ssw0rd!" 申請將 Email 變更為 "retry@example.com"
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "retry@example.com"
    Then 回應狀態碼應為 202

  Scenario: 未登入無法申請
    When 匿名使用者以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "anon-new@example.com"
    Then 回應狀態碼應為 401
    And "anon-new@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 第三方 Bearer Token 不可申請
    When 會員 "old-mail@example.com" 改以含 "profile" 範疇的 Bearer Token 申請將 Email 變更為 "bearer-new@example.com"
    Then 回應狀態碼應為 403
    And "bearer-new@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  Scenario: 60 秒內重複申請被限制，冷卻後可再申請並使舊權杖作廢
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "first-try@example.com"
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "second-try@example.com"
    Then 回應狀態碼應為 429
    And "second-try@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 回應應帶有 Retry-After 標頭
    When 時間經過 59 秒
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "second-try@example.com"
    Then 回應狀態碼應為 429
    When 時間經過 1 秒
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "second-try@example.com"
    Then 回應狀態碼應為 202
    When 使用者以寄到 "first-try@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 410
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"
    When 使用者以寄到 "second-try@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 200

  Scenario: 確認成功後登入 Email 換成新 Email，舊 Email 不能再登入
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "changed@example.com"
    When 使用者以寄到 "changed@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 200
    And 回應的 Email 應為 "changed@example.com"
    And 會員 "old-mail@example.com" 目前的登入 Email 應為 "changed@example.com"
    And 以 Email "changed@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 200
    And 以 Email "old-mail@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 401
    And 會員 "old-mail@example.com" 的 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 會員 "old-mail@example.com" 的 Email 驗證時間應為目前時間

  Scenario: 確認成功後通知舊 Email
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "notify-new@example.com"
    When 使用者以寄到 "notify-new@example.com" 的確認信中的權杖確認 Email 變更
    Then "old-mail@example.com" 應收到 1 封主旨為 "您的登入 Email 已變更" 的信
    And 該信內容應原樣包含 "n***@example.com"
    And 該信內容不應包含 "notify-new"
    And 該信內容應包含 "客服"
    And "notify-new@example.com" 應收到 0 封主旨為 "您的登入 Email 已變更" 的信

  Scenario: 權杖只能使用一次
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "once@example.com"
    And 使用者以寄到 "once@example.com" 的確認信中的權杖確認 Email 變更
    When 使用者再次使用同一個權杖確認 Email 變更
    Then 回應狀態碼應為 410
    And "old-mail@example.com" 應收到 1 封主旨為 "您的登入 Email 已變更" 的信

  Scenario: 權杖超過 24 小時失效
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "late@example.com"
    And 時間經過 86401 秒
    When 使用者以寄到 "late@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 410
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"

  Scenario Outline: 權杖到期前一秒仍有效
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "justintime-<秒>@example.com"
    And 時間經過 <秒> 秒
    When 使用者以寄到 "justintime-<秒>@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 200

    Examples:
      | 秒    |
      | 86399 |

  Scenario: 空權杖
    When 使用者以權杖 "" 確認 Email 變更
    Then 回應狀態碼應為 400

  Scenario: 改密碼後，待確認的 Email 變更作廢
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "after-pw@example.com"
    And 會員 "old-mail@example.com" 將密碼改為 "BrandN3wP@ss2026!"
    When 使用者以寄到 "after-pw@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 410
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"

  Scenario: 登出所有裝置後，待確認的 Email 變更作廢
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "after-logout@example.com"
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 登出所有裝置
    When 使用者以寄到 "after-logout@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 410

  Scenario: 重設密碼後，待確認的 Email 變更作廢
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "after-reset@example.com"
    And 會員 "old-mail@example.com" 已透過忘記密碼流程將密碼重設為 "R3set-P@ssw0rd2026!"
    When 使用者以寄到 "after-reset@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 410

  Scenario: 變更確認成功後，寄到舊 Email 的重設密碼權杖作廢
    Given 會員 "old-mail@example.com" 已申請忘記密碼並取得重設權杖
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "kill-reset@example.com"
    When 使用者以寄到 "kill-reset@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 200
    And 會員 "old-mail@example.com" 的重設權杖使用該權杖重設密碼應回應 410

  Scenario: 權杖未滿 24 小時仍有效（舊版保留）
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "justintime@example.com"
    And 時間經過 86399 秒
    When 使用者以寄到 "justintime@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 200

  Scenario: 不存在的權杖
    When 使用者以權杖 "no-such-token" 確認 Email 變更
    Then 回應狀態碼應為 404

  Scenario: 其他用途的權杖（註冊驗證信）不能拿來確認 Email 變更
    Given 系統有一名狀態為 "Pending" 的會員 "pending-user@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "pending-user@example.com" 有一個尚未使用的註冊驗證權杖 "reg-token-for-email-change-test"
    When 使用者以權杖 "reg-token-for-email-change-test" 確認 Email 變更
    Then 回應狀態碼應為 404
    And 會員 "pending-user@example.com" 的狀態應仍為 "Pending"

  Scenario: 申請後新 Email 被他人搶先使用，確認時回 409，Email 不變且不寄通知
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "race@example.com"
    And 系統有一名狀態為 "Active" 的會員 "race@example.com"，密碼為 "P@ssw0rd2026!"
    When 使用者以寄到 "race@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-in-use"
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"
    And "old-mail@example.com" 應收到 0 封主旨為 "您的登入 Email 已變更" 的信

  Scenario: 兩位會員申請同一個新 Email，先確認者成功，後確認者 409
    Given 系統有一名狀態為 "Active" 的會員 "rival@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "rival@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "contested@example.com"
    And 會員 "rival@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "contested@example.com"
    When 使用者以寄給會員 "old-mail@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 200
    When 使用者以寄給會員 "rival@example.com" 的權杖確認 Email 變更
    Then 回應狀態碼應為 409
    And 會員 "rival@example.com" 目前的登入 Email 仍為 "rival@example.com"

  Scenario: 確認前會員被停權，確認回 409 且 Email 不變
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "susp-new@example.com"
    And 會員 "old-mail@example.com" 已被停權
    When 使用者以寄到 "susp-new@example.com" 的確認信中的權杖確認 Email 變更
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"

  Scenario: 權杖不外洩：資料庫只存雜湊
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "hash-check@example.com"
    Then 資料庫中不應有任何權杖欄位等於寄到 "hash-check@example.com" 的信中的權杖

  # #176：確認請求在登出所有裝置提交前已讀到有效權杖，仍不得在登出作廢權杖後把 Email 改掉。
  Scenario: 登出所有裝置與確認 Email 變更並行時，已作廢的變更權杖不得生效
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "logout-race@example.com"
    When 鎖住會員 "old-mail@example.com" 的變更權杖列後依序送出"登出所有裝置"與確認 Email 變更並放鎖
    Then 並行的"登出所有裝置"應回應 200，確認 Email 變更應回應 410
    And 會員 "old-mail@example.com" 目前的登入 Email 仍為 "old-mail@example.com"
    And "old-mail@example.com" 應收到 0 封主旨為 "您的登入 Email 已變更" 的信

  # #176：確認 Email 變更先完成時，並行登出所有裝置的通知應寄到新 Email。
  Scenario: 確認 Email 變更先完成時，並行登出所有裝置的通知應寄到新 Email
    Given 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "logout-race@example.com"
    When 鎖住會員 "old-mail@example.com" 的會員列後依序送出確認 Email 變更與"登出所有裝置"並放鎖
    Then 並行的"登出所有裝置"應回應 200，確認 Email 變更應回應 200
    And 會員 "old-mail@example.com" 目前的登入 Email 應為 "logout-race@example.com"
    And "logout-race@example.com" 應收到 1 封主旨為 "您已登出所有其他裝置" 的信
    And "old-mail@example.com" 應收到 0 封主旨為 "您已登出所有其他裝置" 的信
