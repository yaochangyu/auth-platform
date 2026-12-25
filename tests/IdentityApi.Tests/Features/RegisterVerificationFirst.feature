# 規格：issue #117（註冊端點防探測：先驗證 Email 再設密碼、已有帳號通知信、Pending 登入回 401 並計入退避）、#142

Feature: 註冊防探測與先驗證 Email 再設密碼
  身為新使用者與平台維運者
  我希望註冊端點不會洩漏帳號是否存在、他人無法先佔用信箱並預先設定密碼
  且尚未驗證的會員登入時回傳一致的 401 與失敗退避

  Background:
    Given 初始化測試伺服器

  Scenario: 申請註冊只需填寫 Email 且回應固定不含 memberId，並透過 Outbox 寄送驗證信與補足最短耗時（R9）
    When 使用者僅以 Email "r117-new@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 申請註冊回應應僅含固定訊息且不包含 memberId、email 與 status
    And 資料庫中不應存在 Email 為 "r117-new@1111.com.tw" 的會員
    And 資料庫中應有 1 封寄給 "r117-new@1111.com.tw" 的註冊驗證信，且連結指向 "/register/complete"

  Scenario: 已存在帳號與未註冊信箱在首次與 60 秒冷卻中回應完全一致（含狀態碼、整份內容與標頭），且寄出通知信（R3、R8、R9）
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "r117-snap-active@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 系統已存在一筆狀態為 Suspended 的會員，Email 為 "r117-snap-susp@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 系統已存在一筆 LDAP 員工會員，Email 為 "r117-snap-ldap@1111.com.tw"
    When 分別以 "R117-SNAP-ACTIVE@1111.com.tw" 與未註冊的 "r117-snap-unknown@1111.com.tw" 各連續申請註冊 2 次
    Then 兩者每一次申請註冊的回應狀態碼、整份內容與標頭（排除 Date）應完全相同，且各自耗時至少 500 毫秒
    And 資料庫中應有 0 封寄給 "r117-snap-active@1111.com.tw" 的註冊驗證信
    And 資料庫中應有 1 封寄給 "r117-snap-active@1111.com.tw" 的已有帳號通知信
    When 使用者僅以 Email "R117-SNAP-SUSP@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 資料庫中應有 1 封寄給 "r117-snap-susp@1111.com.tw" 的已有帳號通知信
    When 使用者僅以 Email "R117-SNAP-LDAP@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 資料庫中應有 1 封寄給 "r117-snap-ldap@1111.com.tw" 的已有帳號通知信
    Then "r117-snap-active@1111.com.tw"、"r117-snap-susp@1111.com.tw"、"r117-snap-ldap@1111.com.tw" 收到的已有帳號通知信內容應完全相同，含登入與忘記密碼連結且不含 token 與帳號狀態

  Scenario: 同一 Email 於 60 秒冷卻期間內重複申請註冊不會重寄驗證信，超過 60 秒後才可重寄且舊權杖失效（R2、R9）
    When 使用者僅以 Email "r117-cooldown@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 資料庫中應有 1 封寄給 "r117-cooldown@1111.com.tw" 的註冊驗證信
    When 使用者僅以 Email "R117-COOLDOWN@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 該次回應耗時應至少 500 毫秒
    And 資料庫中應有 1 封寄給 "r117-cooldown@1111.com.tw" 的註冊驗證信
    When 時間經過 61 秒
    And 使用者僅以 Email "r117-cooldown@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 2 封寄給 "r117-cooldown@1111.com.tw" 的註冊驗證信
    When 使用者以第 1 封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "重寄測試" 呼叫完成註冊 API
    Then 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "重寄測試" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "r117-cooldown@1111.com.tw" 的會員狀態應為 "Active"

  Scenario Outline: 無效 Email 格式或含顯示名稱與註解變體申請註冊時回傳 400（D2）
    When 使用者僅以 Email "<Email>" 呼叫申請註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

    Examples:
      | Email                      |
      | not-an-email               |
      | x<victim@1111.com.tw>      |
      | (a)victim@1111.com.tw      |
      | victim@1111.com.tw(b)      |

  Scenario: 含前後空白的 Email 申請註冊時回傳 400（D2）
    When 使用者以含前後空白的 Email "victim@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details

  Scenario: 申請註冊時多帶 password 與 displayName 仍回 200 且不提前建立會員（R5）
    When 使用者以 Email "r117-extra-fields@1111.com.tw" 並多帶密碼 "Attacker@2026!" 與暱稱 "攻擊者" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 申請註冊回應應僅含固定訊息且不包含 memberId、email 與 status
    And 資料庫中不應存在 Email 為 "r117-extra-fields@1111.com.tw" 的會員

  Scenario: 存量 Pending 會員帶攻擊者憑據時，本人重新申請並完成註冊後原會員 Id 不變且三項資料與安全狀態皆更新為本人值（R5、R8、D5）
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "r117-pending-takeover@1111.com.tw"，密碼為 "Attacker@2026!"，暱稱 "攻擊者"，手機 "0911000111"
    And 會員 "r117-pending-takeover@1111.com.tw" 尚有未使用的 PasswordReset 權杖且已達密碼登入停用
    And 記錄會員 "r117-pending-takeover@1111.com.tw" 的原始 Id 與 SecurityStamp
    When 使用者僅以 Email "R117-Pending-Takeover@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 資料庫中應有 1 封寄給 "r117-pending-takeover@1111.com.tw" 的註冊驗證信
    And 資料庫中應有 0 封寄給 "r117-pending-takeover@1111.com.tw" 的已有帳號通知信
    When 使用者以最新一封註冊驗證信的權杖、密碼 "Victim@2026!"、暱稱 "真正的本人" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "R117-Pending-Takeover@1111.com.tw" 的會員應保留原始 Id、狀態為 "Active"、暱稱為 "真正的本人"、手機號碼為空、已更新 SecurityStamp、寫入 EmailVerifiedAt 與 PasswordChangedAt、舊權杖全數作廢、無密碼歷史且退避與停用已清除
    When 使用者以 Email "R117-Pending-Takeover@1111.com.tw" 密碼 "Attacker@2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    When 使用者以 Email "R117-Pending-Takeover@1111.com.tw" 密碼 "Victim@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 存量 Pending 會員填寫本人手機號碼完成註冊後，手機換成本人的值且未驗證（D5）
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "r117-pending-phone@1111.com.tw"，密碼為 "Attacker@2026!"，暱稱 "舊暱稱"，手機 "0911000111"
    When 使用者僅以 Email "r117-pending-phone@1111.com.tw" 呼叫申請註冊 API
    And 使用者以最新一封註冊驗證信的權杖、密碼 "Victim@2026!"、暱稱 "本人" 與選填手機 "0911000222" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "r117-pending-phone@1111.com.tw" 的會員狀態為 "Active"、手機號碼為 "0911000222" 且 PhoneVerifiedAt 為空

  Scenario: 存量 Pending 會員升版前舊的 EmailVerification 權杖呼叫 verify-email 回 410，狀態維持 Pending（R11、D6）
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "r117-old-link@1111.com.tw"，密碼為 "OldPending@2026!"
    And 會員 "r117-old-link@1111.com.tw" 持有一筆舊的 EmailVerification 權杖 "r117-legacy-verify-token"
    When 使用者攜帶驗證權杖 "r117-legacy-verify-token" 呼叫 Email 驗證 API
    Then 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"
    And 資料庫中 Email 為 "r117-old-link@1111.com.tw" 的會員狀態應為 "Pending"
    When 使用者以 Email "r117-old-link@1111.com.tw" 密碼 "OldPending@2026!" 呼叫登入 API
    Then 回應狀態碼應為 401

  Scenario: 完成註冊時設定密碼與選填手機號碼成功建立 Active 會員並可登入，但未驗證手機不可登入且不擋他人（R12）
    Given 使用者僅以 Email "r117-phone@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "完成會員" 與選填手機 "0988112233" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 完成註冊回應的會員狀態應為 "Active"
    And 資料庫中 Email 為 "r117-phone@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為 "0988112233"
    When 使用者以 Email "r117-phone@1111.com.tw" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    When 使用者以 Email "0988112233" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    Given 使用者僅以 Email "r117-phone-second@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "第二位" 與選填手機 "0988112233" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "r117-phone-second@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為 "0988112233"

  Scenario: 完成註冊時手機號碼格式錯誤回 400 且不核銷權杖，改正後同一權杖可成功完成註冊（R6）
    Given 使用者僅以 Email "r117-bad-phone@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "手機格式錯" 與選填手機 "12345" 呼叫完成註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details
    And 錯誤內容應包含 "phoneNumber" 欄位的錯誤訊息
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "手機格式錯" 與選填手機 "0988112255" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "r117-bad-phone@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為 "0988112255"

  Scenario Outline: 完成註冊驗證參數不合規時回傳 400 並指出欄位（R12）
    Given 使用者僅以 Email "<Email>" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "<密碼>"、確認密碼 "<確認密碼>"、暱稱 "<暱稱>" 呼叫完成註冊 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details
    And 錯誤內容應包含 "<欄位>" 欄位的錯誤訊息

    Examples:
      | Email                      | 密碼          | 確認密碼      | 暱稱   | 欄位            |
      | r117-val-weak@1111.com.tw  | weak          | weak          | 測試   | password        |
      | r117-val-diff@1111.com.tw  | P@ssw0rd2026! | Different1!   | 測試   | confirmPassword |
      | r117-val-name@1111.com.tw  | P@ssw0rd2026! | P@ssw0rd2026! |        | displayName     |

  Scenario: 完成註冊時填寫已被驗證綁定的手機號碼，靜默不填但不回 409
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "r117-bound-owner@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "r117-bound-owner@1111.com.tw" 已驗證綁定手機號碼 "0988112244"
    And 使用者僅以 Email "r117-conflict-phone@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "不衝突" 與選填手機 "0988112244" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    And 資料庫中 Email 為 "r117-conflict-phone@1111.com.tw" 的會員狀態應為 "Active" 且手機號碼為空

  Scenario: 完成註冊使用不存在、已使用或超過 24 小時的權杖分別回傳 404 與 410（R2、R12）
    When 使用者以權杖 "non-existent-reg-token"、密碼 "P@ssw0rd2026!"、暱稱 "無效" 呼叫完成註冊 API
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-not-found"
    Given 使用者僅以 Email "r117-used-token@1111.com.tw" 呼叫申請註冊 API
    When 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "第一次" 呼叫完成註冊 API
    Then 回應狀態碼應為 201
    When 使用者以同一權杖再次呼叫完成註冊 API（密碼 "P@ssw0rd2026!"、暱稱 "第二次"）
    Then 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"
    Given 使用者僅以 Email "r117-expired-token@1111.com.tw" 呼叫申請註冊 API
    When 時間經過 86401 秒
    And 使用者以最新一封註冊驗證信的權杖、密碼 "P@ssw0rd2026!"、暱稱 "過期" 呼叫完成註冊 API
    Then 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"

  Scenario: 並行申請註冊與並行完成註冊（R10）
    When 同時以 "r117-conc-reg@1111.com.tw" 與 "R117-CONC-REG@1111.com.tw" 混合大小寫並行申請註冊 5 筆
    Then 該 5 筆並行申請註冊應全部回應 200 且只寄出 1 封註冊驗證信
    When 使用最新一封註冊驗證信的權杖並行送出 2 筆完成註冊請求
    Then 該 2 筆並行完成註冊應恰有 1 筆回應 201、1 筆回應 410 且資料庫只有 1 筆會員

  Scenario: 申請註冊後、完成前該 Email 已成為 Active 會員時，完成註冊回 409 且既有會員資料不變（R10、D4）
    Given 使用者僅以 Email "r117-race-complete@1111.com.tw" 呼叫申請註冊 API
    And 系統已存在一筆狀態為 Active 的會員，Email 為 "r117-race-complete@1111.com.tw"，密碼為 "Existing@2026!"
    And 記錄會員 "r117-race-complete@1111.com.tw" 的原始 Id 與既有暱稱
    When 使用者以最新一封註冊驗證信的權杖、密碼 "NewPass@2026!"、暱稱 "搶先者" 呼叫完成註冊 API
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-active"
    And 資料庫中 Email 為 "r117-race-complete@1111.com.tw" 的會員應保留原始 Id 與既有暱稱
    When 使用者以 Email "r117-race-complete@1111.com.tw" 密碼 "Existing@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 兩個不同大小寫申請的完成註冊請求同時撞擊 lower(email) 唯一索引時，僅一筆 201 另一筆 409（D4）
    When 兩筆僅 Email 大小寫不同的註冊權杖 "r117-idx-race@1111.com.tw" 與 "R117-IDX-RACE@1111.com.tw" 同時呼叫完成註冊
    Then 該 2 筆完成註冊應恰有 1 筆回應 201、1 筆回應 409 且資料庫只有 1 筆會員

  Scenario: 尚未驗證的 Pending 既有會員登入回傳相同 401 並計入失敗退避（R1、R4）
    Given 系統已存在一筆狀態為 Pending 的會員，Email 為 "r117-pending-401@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 會員 "r117-pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 錯誤標題應為 "Email 或密碼不正確。剛註冊請先收驗證信"
    And 回應不應包含 Set-Cookie 標頭
    When 會員 "r117-pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    When 會員 "r117-pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    When 會員 "r117-pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    Then 回應狀態碼應為 401
    When 會員 "r117-pending-401@1111.com.tw" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.117" 登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario Outline: 所有登入失敗情境的 401 錯誤回應（排除 traceId）皆完全一致且標題正確（R4）
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "r117-401-active@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 系統已存在一筆狀態為 Pending 的會員，Email 為 "r117-401-pending@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以 Email "<Email>" 密碼 "<密碼>" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 錯誤標題應為 "Email 或密碼不正確。剛註冊請先收驗證信"
    And 登入失敗 401 回應（排除 traceId）應與密碼錯誤基準完全一致

    Examples:
      | Email                          | 密碼             |
      | r117-401-active@1111.com.tw    | WrongPass@2026!  |
      | r117-401-nobody@1111.com.tw    | P@ssw0rd2026!    |
      | r117-401-pending@1111.com.tw   | P@ssw0rd2026!    |

  # 規格：issue #159（LDAP 且 Pending 的會員走註冊端點不核發註冊權杖，完成註冊亦不得寫入本機密碼）
  Scenario: LDAP 且 Pending 的會員呼叫申請註冊 API 時不核發註冊權杖，改寄已有帳號通知信且維持 Pending 與無本機密碼（#159）
    Given 系統已存在一筆狀態為 Pending 的 LDAP 員工會員，Email 為 "r159-ldap-pending@1111.com.tw"
    When 使用者僅以 Email "R159-LDAP-PENDING@1111.com.tw" 呼叫申請註冊 API
    Then 回應狀態碼應為 200
    And 申請註冊回應應僅含固定訊息且不包含 memberId、email 與 status
    And 資料庫中應有 0 封寄給 "r159-ldap-pending@1111.com.tw" 的註冊驗證信
    And 資料庫中應有 1 封寄給 "r159-ldap-pending@1111.com.tw" 的已有帳號通知信
    And 資料庫中不應存在 Email 為 "r159-ldap-pending@1111.com.tw" 的註冊驗證權杖
    And 資料庫中 Email 為 "r159-ldap-pending@1111.com.tw" 的 LDAP 員工會員狀態應為 "Pending" 且無本機密碼

  Scenario: 申請註冊後、完成前該 Email 成為 Pending 的 LDAP 員工時，完成註冊回 409 且不寫入本機密碼（#159）
    Given 使用者僅以 Email "r159-ldap-pending-race@1111.com.tw" 呼叫申請註冊 API
    And 系統已存在一筆狀態為 Pending 的 LDAP 員工會員，Email 為 "r159-ldap-pending-race@1111.com.tw"
    When 使用者以最新一封註冊驗證信的權杖、密碼 "Attacker@2026!"、暱稱 "搶先者" 呼叫完成註冊 API
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-active"
    And 資料庫中 Email 為 "r159-ldap-pending-race@1111.com.tw" 的 LDAP 員工會員狀態應為 "Pending" 且無本機密碼

  # 規格：issue #162（申請註冊端點須確保每次回應耗時不少於 500ms，不可提早結束）
  Scenario: 暖機後以多組 Email 各連續申請註冊 2 次，每一次回應耗時都應至少 500 毫秒（#162）
    Given 使用者僅以 Email "r162-reg-warmup@1111.com.tw" 呼叫申請註冊 API
    When 以不同來源 IP 對 10 組不同 Email 各連續呼叫申請註冊 API 2 次
    Then 這 20 次申請註冊回應狀態碼應皆為 200，且每一次耗時應至少 500 毫秒
