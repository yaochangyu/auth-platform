Feature: 忘記密碼與重設密碼流程
  身為忘記密碼的會員
  我希望能透過 Email 申請重設密碼並設定新密碼
  以便在不洩漏帳號是否存在的前提下安全地恢復帳號存取權，並使所有舊裝置的登入立即失效

  Background:
    Given 初始化測試伺服器

  Scenario: 已註冊會員申請忘記密碼成功
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "forgot-existing@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以 Email "forgot-existing@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 系統應為該會員寫入一筆尚未使用的重設密碼驗證權杖
    And 系統應為該會員寫入一筆待發送之重設密碼 Outbox 訊息

  Scenario: 未註冊的 Email 申請忘記密碼仍回傳一致的成功回應
    When 使用者以 Email "forgot-not-registered@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 回應內容的 message 應與已註冊會員申請成功時的回應內容完全相同

  Scenario: Email 格式錯誤時申請忘記密碼失敗
    When 使用者以 Email "not-an-email" 呼叫忘記密碼 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

  Scenario: 60 秒冷卻時間內重複申請忘記密碼遭拒絕
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "forgot-cooldown@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 該會員已於 30 秒前申請過忘記密碼
    When 使用者以 Email "forgot-cooldown@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤

  Scenario: 超過 60 秒冷卻時間後可再次申請忘記密碼
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "forgot-recooldown@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 該會員已於 61 秒前申請過忘記密碼
    When 使用者以 Email "forgot-recooldown@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200

  Scenario: 再次申請忘記密碼時作廢先前尚未使用的重設權杖
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "forgot-invalidate@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 該會員已於 61 秒前申請過忘記密碼並取得驗證權杖 "old-reset-token"
    When 使用者以 Email "forgot-invalidate@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 驗證權杖 "old-reset-token" 應已失效

  # 防帳號探測（#115）：冷卻與回應不因帳號是否存在而不同。資料庫跨情境共用，各情境的 Email 不可重複。

  Scenario: 未註冊的 Email 在冷卻時間內重複申請同樣遭拒絕
    When 使用者以 Email "enum-unknown@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "enum-unknown@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    And 系統不應寄給 "enum-unknown@1111.com.tw" 任何信件

  Scenario Outline: 各種帳號狀態連續申請兩次的回應與未註冊的 Email 完全一致
    Given 系統已存在一筆<帳號狀態>的會員，Email 為 "<會員 Email>"
    When 分別以 "<會員 Email>" 與未註冊的 "<未註冊 Email>" 各連續申請忘記密碼 2 次
    Then 兩者每一次回應的狀態碼、內容與標頭應完全相同（不含 traceId 與 Date）
    And 第 1 次回應狀態碼應為 200，第 2 次應為 429 且 Retry-After 為 60
    And 系統不應寄給 "<未註冊 Email>" 任何信件
    And 系統寄給 "<會員 Email>" 的重設密碼信應為 1 封

    Examples:
      | 帳號狀態         | 會員 Email                    | 未註冊 Email                |
      | 已啟用           | enum-active@1111.com.tw       | enum-none-1@1111.com.tw     |
      | 已停權           | enum-suspended@1111.com.tw    | enum-none-3@1111.com.tw     |
      | 已啟用但未設密碼 | enum-nopassword@1111.com.tw   | enum-none-4@1111.com.tw     |
      | 密碼登入停用     | enum-disabled@1111.com.tw     | enum-none-5@1111.com.tw     |

  Scenario: 冷卻以 Email 計算且不分大小寫
    When 使用者以 Email "enum-case@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "ENUM-Case@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429

  Scenario: 大小寫不同的 Email 仍寄給會員登記的信箱，且不會靜默占用冷卻
    Given 系統已存在一筆已啟用的會員，Email 為 "enum-mixed@1111.com.tw"
    When 使用者以 Email "ENUM-Mixed@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 系統寄給 "enum-mixed@1111.com.tw" 的重設密碼信應為 1 封
    When 使用者以 Email "enum-mixed@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429

  Scenario: 未註冊的 Email 冷卻期滿後可再次申請，被拒絕的請求不延長冷卻
    When 使用者以 Email "enum-expire@1111.com.tw" 呼叫忘記密碼 API
    And 時間經過 30 秒
    And 使用者以 Email "enum-expire@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    When 時間經過 31 秒
    And 使用者以 Email "enum-expire@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200

  Scenario Outline: 同一 Email 併發申請只受理一筆
    Given <前置>
    When 同時以 Email "<Email>" 送出 4 筆忘記密碼申請
    Then 應恰有 1 筆回應 200，其餘 3 筆回應 429
    And 系統寄給 "<Email>" 的重設密碼信應為 <信件數> 封

    Examples:
      | 前置                                                          | Email                          | 信件數 |
      | 系統已存在一筆已啟用的會員，Email 為 "enum-race@1111.com.tw"  | enum-race@1111.com.tw          | 1      |
      | 沒有任何會員使用 "enum-race-none@1111.com.tw"                 | enum-race-none@1111.com.tw     | 0      |

  Scenario: 多個服務實例共用冷卻狀態
    When 使用者以 Email "enum-multi@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "enum-multi@1111.com.tw" 向另一個服務實例呼叫忘記密碼 API
    Then 回應狀態碼應為 429

  Scenario Outline: 受理與冷卻回應都有最短耗時，避免以時間分辨帳號是否存在
    Given <前置>
    And 使用者以 Email "<暖機 Email>" 呼叫忘記密碼 API
    When 使用者以 Email "<Email>" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    When 使用者以 Email "<Email>" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    And 該次回應耗時應至少 500 毫秒

    Examples:
      | 前置                                                          | Email                          | 暖機 Email                     |
      | 系統已存在一筆已啟用的會員，Email 為 "enum-time@1111.com.tw"  | enum-time@1111.com.tw          | enum-warm-1@1111.com.tw        |
      | 沒有任何會員使用 "enum-time-none@1111.com.tw"                 | enum-time-none@1111.com.tw     | enum-warm-2@1111.com.tw        |

  Scenario: 攜帶有效權杖重設密碼成功
    Given 系統已存在一筆狀態為 Active 的會員及其尚未使用的有效重設密碼權杖 "valid-reset-token"，Email 為 "reset-success@1111.com.tw"
    When 使用者攜帶驗證權杖 "valid-reset-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
    And 該會員應可使用新密碼 "N3wP@ssw0rd2026!" 成功登入
    And 該驗證權杖應被標記為已使用

  Scenario Outline: 新密碼驗證失敗時重設密碼失敗
    Given 系統已存在一筆狀態為 Active 的會員及其尚未使用的有效重設密碼權杖 "invalid-input-token"，Email 為 "reset-invalid@1111.com.tw"
    When 使用者攜帶驗證權杖 "invalid-input-token" 設定新密碼 "<newPassword>" 並確認密碼 "<confirmPassword>" 呼叫重設密碼 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

    Examples:
      | newPassword       | confirmPassword |
      | weak              | weak             |
      | N3wP@ssw0rd2026!  | Different1!      |

  Scenario: 查無驗證權杖時重設密碼失敗
    When 使用者攜帶驗證權杖 "unknown-reset-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 404
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤

  Scenario: 驗證權杖已過期或已使用時重設密碼失敗
    Given 系統已存在一筆狀態為 Active 的會員及其已過期或已使用的重設密碼權杖 "expired-reset-token"，Email 為 "reset-expired@1111.com.tw"
    When 使用者攜帶驗證權杖 "expired-reset-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤

  Scenario: 密碼重設成功後使會員所有歷史裝置的 Session Cookie 立即失效
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 該會員已取得尚未使用的有效重設密碼權杖 "revoke-session-token"
    When 使用者攜帶驗證權杖 "revoke-session-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
    When 使用者攜帶重設密碼前的 Session Cookie 呼叫登出 API
    Then 回應狀態碼應為 401

  # 存量 Pending 會員使用忘記密碼（#156）：改寄註冊驗證信，回應不變、不增加探測管道

  Scenario: 存量 Pending 會員申請忘記密碼的回應與未註冊 Email 完全一致，且改寄註冊驗證信（#156）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-forgot-enum@1111.com.tw"
    When 分別以 "PENDING-Forgot-Enum@1111.com.tw" 與未註冊的 "pending-forgot-none@1111.com.tw" 各連續申請忘記密碼 2 次
    Then 兩者每一次回應的狀態碼、內容與標頭應完全相同（不含 traceId 與 Date）
    And 第 1 次回應狀態碼應為 200，第 2 次應為 429 且 Retry-After 為 60
    And 系統不應寄給 "pending-forgot-none@1111.com.tw" 任何信件
    And 系統不應寄給 "PENDING-Forgot-Enum@1111.com.tw" 任何信件
    And 系統寄給 "pending-forgot-enum@1111.com.tw" 的重設密碼信應為 0 封
    And 系統不應為 "pending-forgot-enum@1111.com.tw" 寫入重設密碼驗證權杖
    And 資料庫中應有 1 封寄給 "pending-forgot-enum@1111.com.tw" 的註冊驗證信，且連結指向 "/register/complete"
    And 資料庫中最新註冊驗證權杖的 Email 應精確為 "pending-forgot-enum@1111.com.tw"

  Scenario: 存量 Pending 會員以忘記密碼收到的註冊驗證信完成註冊後啟用並可登入（#156）
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "pending-forgot-complete@1111.com.tw"，密碼為 "OldPending@2026!"，暱稱 "舊暱稱"，手機 "0911222333"
    And 會員 "pending-forgot-complete@1111.com.tw" 尚有未使用的 PasswordReset 權杖且已達密碼登入停用
    When 使用者以 Email "pending-forgot-complete@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 系統寄給 "pending-forgot-complete@1111.com.tw" 的重設密碼信應為 0 封
    And 資料庫中應有 1 封寄給 "pending-forgot-complete@1111.com.tw" 的註冊驗證信，且連結指向 "/register/complete"
    When 使用者以 "pending-forgot-complete@1111.com.tw" 收到的第 1 封註冊驗證信權杖、密碼 "N3wPending@2026!"、暱稱 "啟用本人" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "pending-forgot-complete@1111.com.tw" 的會員狀態應為 "Active"
    And 會員 "pending-forgot-complete@1111.com.tw" 的既有 PasswordReset 權杖應已作廢
    When 使用者以 Email "pending-forgot-complete@1111.com.tw" 密碼 "N3wPending@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 存量 Pending 會員超過 60 秒冷卻後再次申請忘記密碼可重寄註冊驗證信，舊驗證信權杖失效（#156）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-forgot-resend@1111.com.tw"
    When 使用者以 Email "pending-forgot-resend@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 1 封寄給 "pending-forgot-resend@1111.com.tw" 的註冊驗證信
    When 時間經過 61 秒
    And 使用者以 Email "pending-forgot-resend@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 2 封寄給 "pending-forgot-resend@1111.com.tw" 的註冊驗證信
    When 使用者以 "pending-forgot-resend@1111.com.tw" 收到的第 1 封註冊驗證信權杖、密碼 "N3wPending@2026!"、暱稱 "舊信失敗" 呼叫完成註冊 API
    Then 回應狀態碼應為 410
    When 使用者以 "pending-forgot-resend@1111.com.tw" 收到的第 2 封註冊驗證信權杖、密碼 "N3wPending@2026!"、暱稱 "新信成功" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "pending-forgot-resend@1111.com.tw" 的會員狀態應為 "Active"

  Scenario: 存量 Pending 會員先申請註冊再立即申請忘記密碼，受共用註冊冷卻保護不重寄且不作廢既有權杖（#156）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-reg-then-forgot@1111.com.tw"
    When 使用者僅以 Email "pending-reg-then-forgot@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "pending-reg-then-forgot@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "pending-reg-then-forgot@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    And 資料庫中應有 1 封寄給 "pending-reg-then-forgot@1111.com.tw" 的註冊驗證信
    And 系統寄給 "pending-reg-then-forgot@1111.com.tw" 的重設密碼信應為 0 封
    When 使用者以 "pending-reg-then-forgot@1111.com.tw" 收到的第 1 封註冊驗證信權杖、密碼 "N3wPending@2026!"、暱稱 "先註冊" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "pending-reg-then-forgot@1111.com.tw" 的會員狀態應為 "Active"

  Scenario: 存量 Pending 會員先申請忘記密碼再立即申請註冊，受共用註冊冷卻保護不重寄且不作廢既有權杖（#156）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-forgot-then-reg@1111.com.tw"
    When 使用者以 Email "pending-forgot-then-reg@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    When 使用者僅以 Email "pending-forgot-then-reg@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 1 封寄給 "pending-forgot-then-reg@1111.com.tw" 的註冊驗證信
    And 系統寄給 "pending-forgot-then-reg@1111.com.tw" 的重設密碼信應為 0 封
    When 使用者以 "pending-forgot-then-reg@1111.com.tw" 收到的第 1 封註冊驗證信權杖、密碼 "N3wPending@2026!"、暱稱 "先忘記密碼" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "pending-forgot-then-reg@1111.com.tw" 的會員狀態應為 "Active"

  Scenario: 存量 Pending 會員在會員列鎖定時併發申請忘記密碼與申請註冊不死結且僅寄 1 封註冊驗證信（D1）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-lock-reg@1111.com.tw"
    When 鎖住 "pending-lock-reg@1111.com.tw" 會員列後依序送出忘記密碼與申請註冊並放鎖
    Then 兩筆併發請求應皆回應 200 且註冊驗證信共 1 封

  Scenario: 存量 Pending 會員在會員列鎖定時併發申請忘記密碼與完成註冊不死結且舊權杖回 410（Q1）
    Given 系統已存在一筆待驗證的會員，Email 為 "pending-lock-complete@1111.com.tw"
    And 已為 "pending-lock-complete@1111.com.tw" 產生有效的註冊驗證權杖 "lock-complete-tok"
    When 鎖住 "pending-lock-complete@1111.com.tw" 註冊權杖列後依序送出忘記密碼與完成註冊（權杖 "lock-complete-tok"）並放鎖
    Then 忘記密碼應回應 200 且完成註冊應回應 410

  # 規格：issue #162（忘記密碼端點於 200 與冷卻 429 皆須確保回應耗時不少於 500ms，不可提早結束）
  Scenario: 暖機後以多組 Email 各連續申請忘記密碼 2 次，200 與冷卻 429 回應耗時都應至少 500 毫秒（#162）
    Given 使用者以 Email "r162-forgot-warmup@1111.com.tw" 呼叫忘記密碼 API
    When 以不同來源 IP 對 10 組不同 Email 各連續呼叫忘記密碼 API 2 次
    Then 這 10 組忘記密碼應皆為第 1 次 200 與第 2 次冷卻 429，且全部 20 次耗時應至少 500 毫秒
