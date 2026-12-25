# 規格：issue #117（註冊端點防探測：先驗證 Email 再設密碼、Pending 登入回 401 並計入退避）、#142

Feature: 註冊防探測與先驗證 Email 再設密碼
  身為新使用者與平台維運者
  我希望註冊端點不會洩漏帳號是否存在、他人無法先佔用信箱並預先設定密碼
  且尚未驗證的會員登入時回傳一致的 401 與失敗退避

  Background:
    Given 初始化測試伺服器

  Scenario: 申請註冊只需填寫 Email 且回應固定不含 memberId，並透過 Outbox 寄送驗證信
    When 使用者僅以 Email "new-verify-first@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 申請註冊回應應僅含固定訊息且不包含 memberId、email 與 status
    And 資料庫中不應存在 Email 為 "new-verify-first@1111.com.tw" 的會員
    And 資料庫中應有 1 封寄給 "new-verify-first@1111.com.tw" 的註冊驗證信

  Scenario Outline: 已存在帳號以相同或不同大小寫申請註冊時，回應與未註冊完全相同且不洩漏
    Given 系統已存在一筆狀態為 <狀態> 的會員，Email 為 "<已存在Email>"，密碼為 "P@ssw0rd2026!"
    When 使用者僅以 Email "<申請Email>" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 申請註冊回應應與未註冊信箱完全一致且不包含 memberId
    And 資料庫中應有 0 封寄給 "<申請Email>" 的註冊驗證信

    Examples:
      | 狀態      | 已存在Email                    | 申請Email                      |
      | Active    | enum-active@1111.com.tw        | ENUM-ACTIVE@1111.com.tw        |
      | Suspended | enum-suspended@1111.com.tw     | Enum-Suspended@1111.com.tw     |

  Scenario: 同一 Email 於 60 秒冷卻期間內重複申請註冊不會重寄驗證信，超過 60 秒後才可重寄且舊權杖失效
    When 使用者僅以 Email "cooldown-reg@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 1 封寄給 "cooldown-reg@1111.com.tw" 的註冊驗證信
    When 使用者僅以 Email "COOLDOWN-REG@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 1 封寄給 "cooldown-reg@1111.com.tw" 的註冊驗證信
    When 時間經過 61 秒
    And 使用者僅以 Email "cooldown-reg@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 2 封寄給 "cooldown-reg@1111.com.tw" 的註冊驗證信
    When 使用者以第 1 封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "重寄測試" 呼叫完成註冊 API
    Then 回應狀態碼應為 410
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "重寄測試" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "cooldown-reg@1111.com.tw" 的會員狀態應為 "Active"

  Scenario: 無效 Email 格式申請註冊時回傳 400
    When 使用者僅以 Email "not-an-email" 呼叫申請註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

  Scenario: 完成註冊時設定密碼與選填手機號碼成功建立 Active 會員並可登入
    Given 使用者僅以 Email "complete-phone@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "完成會員" 與選填手機 "0988112233" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 完成註冊回應的會員狀態應為 "Active"
    And 資料庫中 Email 為 "complete-phone@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為 "0988112233"
    When 使用者以 Email "complete-phone@1111.com.tw" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 完成註冊時手機號碼格式不符規則應回傳 400
    Given 使用者僅以 Email "bad-phone-complete@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "手機格式錯" 與選填手機 "12345" 呼叫完成註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

  Scenario: 完成註冊時填寫已被驗證綁定的手機號碼，靜默不填但不回 409
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "bound-phone-owner@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "bound-phone-owner@1111.com.tw" 已驗證綁定手機號碼 "0988112244"
    And 使用者僅以 Email "complete-conflict-phone@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "不衝突" 與選填手機 "0988112244" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "complete-conflict-phone@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為空

  Scenario: 他人先以受害者 Email 申請註冊時，本人重寄驗證並設定密碼後只能以本人的密碼登入（#142）
    Given 使用者僅以 Email "victim-142@1111.com.tw" 呼叫申請註冊 API
    And 時間經過 61 秒
    When 使用者僅以 Email "victim-142@1111.com.tw" 呼叫申請註冊 API
    And 使用者以最新一封註冊驗證信的權杖、密碼 "VictimPass@2026!"、暱稱 "本人" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    When 使用者以 Email "victim-142@1111.com.tw" 密碼 "AttackerPass@2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    When 使用者以 Email "victim-142@1111.com.tw" 密碼 "VictimPass@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 完成註冊使用不存在或已使用的權杖分別回傳 404 與 410
    When 使用者以權杖 "non-existent-reg-token"、密碼 "P@ssw0rd2026!"、暱稱 "無效" 呼叫完成註冊 API
    Then 回應狀態碼應為 404
    Given 使用者僅以 Email "used-token-reg@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "第一次" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    When 使用者以同一權杖再次呼叫完成註冊 API（密碼 "P@ssw0rd2026!"、暱稱 "第二次"）
    Then 回應狀態碼應為 410

  Scenario: 尚未驗證的 Pending 既有會員登入回傳相同 401 並加註「剛註冊請先收驗證信」，且計入失敗退避
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "pending-401@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 會員 "pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 錯誤標題應包含 "剛註冊請先收驗證信"
    And 錯誤標題不應包含 "尚未啟用"
    And 回應不應包含 Set-Cookie 標頭
    When 從 IP "203.0.113.117" 以密碼 "P@ssw0rd2026!" 登入 "pending-401@1111.com.tw" 3 次
    Then 回應狀態碼應為 401
    When 會員 "pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario Outline: 所有登入失敗情境的 401 錯誤訊息皆加註「剛註冊請先收驗證信」且彼此一致
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "login-msg-active@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以 Email "<Email>" 密碼 "<密碼>" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 錯誤標題應包含 "剛註冊請先收驗證信"

    Examples:
      | Email                        | 密碼             |
      | login-msg-active@1111.com.tw | WrongPass@2026!  |
      | nobody-117@1111.com.tw       | P@ssw0rd2026!    |
