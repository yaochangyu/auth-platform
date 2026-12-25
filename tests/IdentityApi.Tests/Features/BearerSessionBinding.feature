Feature: Bearer Token 綁定登入 Session
  身為在行動 App 登入的會員
  我希望在網頁的裝置清單撤銷該裝置後，App 持有的 Access Token 立即失效
  以便遺失手機時可以單獨登出該裝置，第三方應用程式的 Token 也依同一規則失效

  # 會員授權的 Access Token（第一方與第三方，ADR 0018）帶有 sid。沒有 sid 的只剩升版前簽發、尚未到期的 Token。
  # Bearer 驗證與 Cookie 驗證一樣每次請求查詢 Session，並以相同的節流間隔更新最後活動時間。

  Background:
    Given 初始化測試伺服器與授權中心 JWKS 金鑰環境

  Scenario: 帶有效 Session 的 sid 的 Access Token 可呼叫 API
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200

  Scenario: Session 被撤銷後，Access Token 立即失效
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    And 該行動端 Session 已被撤銷
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: Session 最後活動超過 14 天，Access Token 失效
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    And 該行動端 Session 的最後活動時間為 14 天又 1 分鐘前
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: Session 建立已滿 30 天，即使近期仍有活動，Access Token 也失效
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    And 該行動端 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: Token 的 sid 屬於其他會員的 Session 時被拒絕
    Given 資料庫中存在一名已啟用之會員
    And 另一位會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定另一位會員 Session 的 Bearer Token
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: Token 的 sid 查無對應 Session 時被拒絕
    Given 資料庫中存在一名已啟用之會員
    And 授權中心已為該會員簽發綁定不存在 Session 的 Bearer Token
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: Token 的 sid 不是合法識別碼時被拒絕（不得當成沒有 sid 而放行）
    Given 資料庫中存在一名已啟用之會員
    And 授權中心已為該會員簽發 sid 格式不正確的 Bearer Token
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 401

  Scenario: 升版前簽發、不帶 sid 的 Access Token 到期前不受該會員任何 Session 撤銷影響
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 該行動端 Session 已被撤銷
    And 授權中心已為該會員簽發包含 "profile" 範疇與合法 "sub" 之 RS256 Bearer Token
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200

  Scenario: 會員撤銷行動端 Session，不影響同一會員另一個 Session 的 Token
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 該會員另有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定另一個 Session 的 Bearer Token
    And 該行動端 Session 已被撤銷
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200

  Scenario: 以 Bearer Token 呼叫 API 會更新 Session 的最後活動時間
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    And 該行動端 Session 的最後活動時間為 10 分鐘前
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200
    And 該行動端 Session 的最後活動時間應為目前時間

  Scenario: 近期已有活動時不重複寫入最後活動時間
    Given 資料庫中存在一名已啟用之會員
    And 該會員有一個有效的行動端 Session
    And 授權中心已為該會員簽發綁定該 Session 的 Bearer Token
    And 該行動端 Session 的最後活動時間為 1 分鐘前
    When 客戶端攜帶該 Token 呼叫取得個人檔案 API
    Then 回應狀態碼應為 200
    And 該行動端 Session 的最後活動時間應維持為 1 分鐘前
