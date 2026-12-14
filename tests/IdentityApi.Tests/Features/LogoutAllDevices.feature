Feature: 登出所有裝置
  身為擔心帳號被他人使用的會員
  我希望能一次登出其他所有裝置，並讓第三方應用程式也無法再存取我的帳號
  以便我在目前操作的這台裝置不必重新登入

  # 「有效 Session」的定義同 Sessions.feature。
  # OAuth 資料表（openiddict_tokens、openiddict_authorizations）由測試執行前建立最小結構
  # （id、subject、status，tokens 另有 authorization_id），欄位名稱與型別比照 auth-server 實際結構。
  # 待辦：信任裝置的清除（規格 Story 17）隨 2FA 工單（#76）一併補上，本工單不涵蓋。

  Background:
    Given 初始化測試伺服器

  Scenario: 登出所有裝置後撤銷其他 Session，目前這台保留
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 200
    And 該會員共有 2 筆 Session 紀錄
    And 該會員應有 1 筆有效 Session
    And 「裝置 A」的 Session 應仍有效
    And 「裝置 B」的 Session 紀錄應已記錄撤銷時間
    And 使用者攜帶「裝置 A」的 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 使用者攜帶「裝置 B」的 Session Cookie 呼叫取得個人檔案 API 應回應 401

  Scenario: 登出所有裝置不輪替安全戳記，目前這台仍可使用
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 記下該會員目前的安全戳記
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 200
    And 該會員的安全戳記應與記下的相同
    And 使用者攜帶「裝置 A」的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 登出所有裝置時撤銷該會員的第三方 OAuth token 與 authorization，不影響其他會員
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 該會員已授權第三方應用程式，產生 1 筆有效的 OAuth token 與 1 筆有效的 OAuth authorization
    And 另一位會員已成功登入並取得有效的 Session Cookie
    And 另一位會員已授權第三方應用程式，產生 1 筆有效的 OAuth token 與 1 筆有效的 OAuth authorization
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 200
    And 該會員應有 1 筆已撤銷的 OAuth token 與 1 筆已撤銷的 OAuth authorization
    And 另一位會員應仍有 1 筆有效的 OAuth token 與 1 筆有效的 OAuth authorization
    And 另一位會員應仍有 1 筆有效 Session

  Scenario: 登出所有裝置後寄出 Email 通知
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 200
    And 系統應為該會員寫入 1 筆登出所有裝置通知 Outbox 訊息

  Scenario: 密碼錯誤時不撤銷任何 Session、不撤銷 OAuth token、不寄通知
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    And 該會員已授權第三方應用程式，產生 1 筆有效的 OAuth token 與 1 筆有效的 OAuth authorization
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "WrongPassword@1" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 401
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤，標題包含 "目前密碼不正確"
    And 該會員應有 2 筆有效 Session
    And 該會員應仍有 1 筆有效的 OAuth token 與 1 筆有效的 OAuth authorization
    And 系統應為該會員寫入 0 筆登出所有裝置通知 Outbox 訊息

  Scenario: 未提供密碼時回傳 400，不做任何撤銷
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details
    And 該會員應有 2 筆有效 Session

  Scenario: 未登入時呼叫登出所有裝置回傳 401
    When 使用者未攜帶 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    Then 回應狀態碼應為 401
