Feature: 伺服器端 Session 管理
  身為已登入的會員
  我希望每一次登入都對應一筆伺服器端 Session，並可被撤銷或自然過期
  以便登出後舊的 Cookie 不能再使用，且閒置過久或超過上限的登入會自動失效

  # 名詞定義：
  # - 「有效 Session」：未被撤銷，且以測試時鐘計算，未閒置超過 14 天、建立也未滿 30 天
  # - 閒置與上限由伺服器端 Session 判定，期限類情境以直接設定 Session 的時間欄位來製造，
  #   避免被 Cookie 自身的到期時間搶先擋下而得到假通過
  # - 最後活動時間的節流間隔為 5 分鐘（剛好 5 分鐘的邊界不在本次驗證範圍）

  Background:
    Given 初始化測試伺服器

  Scenario: 登入成功時建立一筆有效 Session 並發放持久 Cookie
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "session-create@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以 Email "session-create@1111.com.tw" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 該會員應有 1 筆有效 Session
    And 回應標頭 Set-Cookie 的到期時間應為目前時間加 14 天

  Scenario: 登入失敗時不建立 Session
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "session-fail@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以錯誤密碼呼叫登入 API
    Then 回應狀態碼應為 401
    And 該會員應有 0 筆有效 Session

  Scenario: 攜帶有效 Session Cookie 可呼叫受保護 API
    Given 使用者已成功登入並取得有效的 Session Cookie
    When 使用者攜帶該 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200

  Scenario: 登出後 Session 被撤銷，舊 Cookie 無法再使用
    Given 使用者已成功登入並取得有效的 Session Cookie
    When 使用者攜帶該 Session Cookie 呼叫登出 API
    And 使用者攜帶該 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401
    And 該會員應有 0 筆有效 Session
    And 該 Session 紀錄仍存在且已記錄撤銷時間

  Scenario: 登出其中一台裝置不影響同一會員的另一台裝置
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 呼叫登出 API
    Then 使用者攜帶「裝置 B」的 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 該會員應有 1 筆有效 Session

  Scenario: Session 在伺服器端被撤銷（非經登出）後，下一次請求立即被拒絕
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 該會員的 Session 已在伺服器端被撤銷
    When 使用者攜帶該 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: 最後活動超過 14 天的 Session 失效且紀錄保留
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 該 Session 的最後活動時間為 14 天又 1 分鐘前
    When 使用者攜帶該 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401
    And 該 Session 紀錄仍存在

  Scenario: 即使近期仍有活動，建立已滿 30 天的 Session 仍失效且紀錄保留
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 該 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前
    When 使用者攜帶該 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401
    And 該 Session 紀錄仍存在

  Scenario: 有活動時滑動期限會延長（端到端）
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 時間經過 10 天
    And 使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API
    And 時間經過 10 天
    When 使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200

  Scenario: 有活動時 Cookie 到期時間與 Session 滑動期限一致
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 時間經過 6 天
    When 使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API
    Then 回應標頭 Set-Cookie 的到期時間應為目前時間加 14 天

  Scenario: 最後活動時間有節流，短時間內不會重複寫入
    Given 使用者已成功登入並取得有效的 Session Cookie
    And 時間經過 1 分鐘
    When 使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API
    Then 該 Session 的最後活動時間應等於登入時間
    When 時間經過 5 分鐘
    And 使用者攜帶最新的 Session Cookie 呼叫取得個人檔案 API
    Then 該 Session 的最後活動時間應為目前時間

  Scenario: 不含 Session 識別碼的舊格式 Cookie 一律視為失效
    Given 系統已存在一筆狀態為 Active 的會員，Email 為 "session-legacy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 一張不含 Session 識別碼、其餘（含目前安全戳記）皆有效的舊格式 Session Cookie
    When 使用者攜帶該舊格式 Session Cookie 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: 變更密碼後重新發行的 Cookie 仍可使用，且不新增 Session
    Given 使用者已成功登入並取得有效的 Session Cookie
    When 使用者攜帶該 Session Cookie 以舊密碼 "P@ssw0rd2026!" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫變更密碼 API
    Then 使用者攜帶回應中重新發行的 Session Cookie 呼叫取得個人檔案 API 應成功
    And 該會員應有 1 筆有效 Session
