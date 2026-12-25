Feature: 登入中的裝置與單機登出
  身為會員
  我希望看到目前有哪些裝置登入我的帳號，並能單獨登出陌生或遺失的裝置
  以便不必登出所有裝置也能處理單一可疑登入

  # 一台裝置 = 一個有效的 Session。地點與裝置資訊取自該 Session 登入當下的登入紀錄（#64）。
  # 有效條件與 Cookie 驗證相同：未撤銷、最後活動未滿 14 天、建立未滿 30 天。
  # 排序：最後活動時間由新到舊；有效 Session 最長存活 30 天，數量有限，不分頁。
  # 一個 Session 的地點與裝置取自該 Session 最早一筆成功登入紀錄。
  # 瀏覽器別名：Windows Chrome、iPhone Safari、Android Chrome。

  Background:
    Given 初始化測試伺服器

  Scenario: 清單依最後活動時間由新到舊，標示目前這台並顯示地點與裝置
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-list@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫對 IP "203.0.113.70" 的查詢結果為國家 "TW"、城市 "Taipei"
    And 地理位置資料庫對 IP "198.51.100.71" 的查詢結果為國家 "JP"、城市 "Tokyo"
    And 會員 "dev-list@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.70"，瀏覽器為 "Windows Chrome"
    And 時間經過 1 分鐘
    And 會員 "dev-list@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "198.51.100.71"，瀏覽器為 "iPhone Safari"
    And 時間經過 1 分鐘
    When 「裝置 A」查詢登入中的裝置
    Then 回應狀態碼應為 200
    And 回應的裝置清單依序應為 "裝置 B、裝置 A"
    And 回應中「裝置 A」應為目前這台，「裝置 B」不是
    And 回應中「裝置 A」的地點為國家 "TW"、城市 "Taipei"，裝置為 "desktop"、作業系統 "Windows"、瀏覽器 "Chrome"
    And 回應中「裝置 B」的地點為國家 "JP"、城市 "Tokyo"，裝置為 "mobile"、作業系統 "iOS"、瀏覽器 "Safari"

  Scenario: 清單不含 IP
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-noip@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-noip@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.72"，瀏覽器為 "Windows Chrome"
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單不應包含 IP 欄位
    And 回應內容不應包含 IP 值 "203.0.113.72"

  Scenario: 已撤銷與已過期的 Session 不列出
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-expired@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-expired@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.73"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-expired@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.74"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-expired@example.com" 在「裝置 C」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.75"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-expired@example.com" 在「裝置 D」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.76"，瀏覽器為 "Windows Chrome"
    And 「裝置 B」的 Session 已被撤銷
    And 「裝置 C」的 Session 最後活動時間為 14 天又 1 分鐘前
    And 「裝置 D」的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單依序應為 "裝置 A"

  Scenario: 沒有對應登入紀錄的 Session 仍列出，地點與裝置為未知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-legacy@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-legacy@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.77"，瀏覽器為 "Windows Chrome"
    And 該會員另有一個沒有任何登入紀錄的有效 Session「裝置 L」
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單共 2 台
    And 回應中「裝置 L」的地點為未知，裝置為 "unknown"、作業系統 "unknown"、瀏覽器 "unknown"

  Scenario: 只列出自己的裝置
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-mine@example.com"，密碼為 "P@ssw0rd2026!"
    And 已存在一名狀態為 "Active" 的會員，Email 為 "dev-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-other@example.com" 在「裝置 X」以密碼 "P@ssw0rd2026!" 登入，IP 為 "198.51.100.78"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-mine@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.78"，瀏覽器為 "Windows Chrome"
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單依序應為 "裝置 A"

  Scenario: 單獨登出另一台裝置，該裝置立即被拒，其他裝置不受影響
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-revoke@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-revoke@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.79"，瀏覽器為 "Windows Chrome"
    And 時間經過 1 分鐘
    And 會員 "dev-revoke@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.80"，瀏覽器為 "iPhone Safari"
    And 時間經過 1 分鐘
    And 會員 "dev-revoke@example.com" 在「裝置 C」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.81"，瀏覽器為 "Android Chrome"
    And 時間經過 1 分鐘
    When 「裝置 A」登出「裝置 B」
    Then 回應狀態碼應為 204
    And 「裝置 B」的 Session Cookie 呼叫取得個人檔案 API 應回應 401
    And 「裝置 A」的 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 「裝置 C」的 Session Cookie 呼叫取得個人檔案 API 應回應 200
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單依序應為 "裝置 C、裝置 A"

  Scenario: 不可從清單登出目前這台
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-self@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-self@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.82"，瀏覽器為 "Windows Chrome"
    When 「裝置 A」登出「裝置 A」
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-revoke-current-session"
    And 「裝置 A」的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 登出不存在的裝置
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-missing@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-missing@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.83"，瀏覽器為 "Windows Chrome"
    When 「裝置 A」登出一個不存在的裝置
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/session-not-found"

  Scenario: 不能登出其他會員的裝置，也不洩漏其存在
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-attacker@example.com"，密碼為 "P@ssw0rd2026!"
    And 已存在一名狀態為 "Active" 的會員，Email 為 "dev-victim@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-victim@example.com" 在「裝置 X」以密碼 "P@ssw0rd2026!" 登入，IP 為 "198.51.100.84"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-attacker@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.84"，瀏覽器為 "Windows Chrome"
    When 「裝置 A」登出「裝置 X」
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/session-not-found"
    And 「裝置 X」的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 已登出的裝置不能再登出一次
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-twice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-twice@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.85"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-twice@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.86"，瀏覽器為 "Windows Chrome"
    And 「裝置 A」登出「裝置 B」
    When 「裝置 A」登出「裝置 B」
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/session-not-found"

  Scenario Outline: 已過期的裝置不能登出
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-<代號>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-<代號>@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.90"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-<代號>@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.91"，瀏覽器為 "Windows Chrome"
    And <Session 狀態>
    When 「裝置 A」登出「裝置 B」
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/session-not-found"

    Examples:
      | 代號     | Session 狀態                                                     |
      | idle     | 「裝置 B」的 Session 最後活動時間為 14 天又 1 分鐘前                 |
      | absolute | 「裝置 B」的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前 |

  Scenario: 未登入不能查詢或登出裝置
    When 未攜帶 Session Cookie 查詢登入中的裝置
    Then 回應狀態碼應為 401
    When 未攜帶 Session Cookie 登出一個不存在的裝置
    Then 回應狀態碼應為 401

  Scenario: 第三方 Bearer Token 不能查詢或登出裝置
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-bearer@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "dev-bearer@example.com" 改以含 "profile" 範疇的 Bearer Token 查詢登入中的裝置
    Then 回應狀態碼應為 403
    When 會員 "dev-bearer@example.com" 改以含 "profile" 範疇的 Bearer Token 登出一個不存在的裝置
    Then 回應狀態碼應為 403

  Scenario: 最後活動時間反映節流更新：超過 5 分鐘未動的裝置，被查詢時更新為目前時間
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-touch@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-touch@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.92"，瀏覽器為 "Windows Chrome"
    And 時間經過 1 分鐘
    And 會員 "dev-touch@example.com" 在「裝置 B」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.93"，瀏覽器為 "Windows Chrome"
    And 時間經過 6 分鐘
    When 「裝置 A」查詢登入中的裝置
    Then 回應的裝置清單依序應為 "裝置 A、裝置 B"
    And 回應中「裝置 A」的最後活動時間應為目前時間

  Scenario: 登出行動端裝置後，其 Bearer Token 立即失效，升版前簽發、不帶 sid 的第三方 Token 到期前不受影響
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "dev-mobile@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dev-mobile@example.com" 在「裝置 A」以密碼 "P@ssw0rd2026!" 登入，IP 為 "203.0.113.94"，瀏覽器為 "Windows Chrome"
    And 會員 "dev-mobile@example.com" 另有一個行動端 Session「裝置 M」，並持有綁定該 Session 的 Bearer Token
    And 會員 "dev-mobile@example.com" 持有不帶 sid 的第三方 Bearer Token
    And 「裝置 M」的 Bearer Token 呼叫取得個人檔案 API 應回應 200
    When 「裝置 A」登出「裝置 M」
    Then 回應狀態碼應為 204
    And 「裝置 M」的 Bearer Token 呼叫取得個人檔案 API 應回應 401
    And 不帶 sid 的第三方 Bearer Token 呼叫取得個人檔案 API 應回應 200
