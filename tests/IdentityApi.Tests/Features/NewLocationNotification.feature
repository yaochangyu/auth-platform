Feature: 新位置登入通知
  身為會員
  我希望從陌生的國家或裝置登入時收到 Email
  以便帳號被盜用時能盡快發現並處理

  # 判斷規則（ADR-0012）：
  # - 基準 = 該會員近 90 天內的「成功」登入紀錄（不含本次）；失敗紀錄不計入；沒有基準（第一次登入或 90 天內無成功登入）不通知。
  # - 新位置 = 本次的國家未曾出現在基準中，或本次的裝置（類型＋作業系統）未曾出現在基準中；瀏覽器種類與版本不列入比對。
  # - 本次地點為「未知」（GeoIP 查不到）一律不通知；本次裝置無法辨識時，只以國家判斷。
  # - 只有成功登入才可能通知；通知經 Transactional Outbox 寄出，與登入紀錄在同一個交易內寫入。
  # 瀏覽器別名：Windows Chrome / Windows Edge（desktop·Windows）、Mac Safari（desktop·macOS）、iPhone Safari（mobile·iOS）、Android Chrome（mobile·Android）、無法辨識。

  Background:
    Given 初始化測試伺服器
    And 地理位置資料庫對 IP "203.0.113.101" 的查詢結果為國家 "TW"、城市 "Taipei"
    And 地理位置資料庫對 IP "198.51.100.102" 的查詢結果為國家 "JP"、城市 "Tokyo"

  Scenario: 從近 90 天未出現過的國家登入時寄出通知，內容含時間、地點、裝置與處理建議
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-country@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-country@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-country@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-country@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信
    And 該通知信內容應包含 "JP"
    And 該通知信內容應包含 "Tokyo"
    And 該通知信內容應包含 "Windows"
    And 該通知信內容應包含 "198.51.100.102"
    And 該通知信內容應包含 "重設密碼"
    And 該通知信內容應包含 "登出所有裝置"

  Scenario Outline: 同國家但裝置的類型或作業系統未曾出現時寄出通知（兩者分開比對）
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-device-<代號>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-device-<代號>@example.com" 在 10 天前曾從國家 "TW" 以 "<基準類型>"、"<基準系統>" 裝置成功登入
    When 會員 "loc-device-<代號>@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.101" 使用 "<瀏覽器>" 登入
    Then 會員 "loc-device-<代號>@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

    Examples:
      | 代號   | 基準類型 | 基準系統 | 瀏覽器         | 說明                         |
      | os     | desktop  | Windows  | Mac Safari     | 類型相同、作業系統不同       |
      | type   | mobile   | iOS      | iPad Safari    | 作業系統相同、類型不同       |
      | both   | desktop  | Windows  | iPhone Safari  | 類型與作業系統都不同         |

  Scenario Outline: 同國家且裝置類型與作業系統相同，瀏覽器是否相同都不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-same-<代號>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-same-<代號>@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-same-<代號>@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.101" 使用 "<瀏覽器>" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-same-<代號>@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

    Examples:
      | 代號       | 瀏覽器         |
      | same       | Windows Chrome |
      | edge-only  | Windows Edge   |

  Scenario: 第一次登入沒有比對基準，不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-first@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "loc-first@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-first@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 地點查不到（未知）時不通知，即使裝置是新的
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-unknown@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-unknown@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-unknown@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "192.0.2.200" 使用 "iPhone Safari" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-unknown@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 超過 90 天的成功紀錄不列入比對
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-old@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-old@example.com" 在 100 天前曾從國家 "JP" 以 "desktop"、"Windows" 裝置成功登入
    And 會員 "loc-old@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-old@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-old@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 近 90 天內只有超過期限的成功紀錄時沒有比對基準，不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-expired@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-expired@example.com" 在 100 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-expired@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-expired@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 失敗的登入紀錄不列入比對
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-failed@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-failed@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    And 會員 "loc-failed@example.com" 在 5 天前曾從國家 "JP" 以 "desktop"、"Windows" 裝置登入失敗
    When 會員 "loc-failed@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-failed@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 從新國家登入失敗不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-wrongpw@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-wrongpw@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-wrongpw@example.com" 以密碼 "Wrong-P@ssw0rd!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 回應狀態碼應為 401
    And 會員 "loc-wrongpw@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 同一個新位置第二次登入不再通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-twice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-twice@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    And 會員 "loc-twice@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    When 會員 "loc-twice@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-twice@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 本次裝置無法辨識，但國家是新的，仍通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-nodevice-new@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-nodevice-new@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-nodevice-new@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "無法辨識" 登入
    Then 會員 "loc-nodevice-new@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 基準中地點未知的成功紀錄算作有基準，但不計入已出現的國家
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-nullbase@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-nullbase@example.com" 在 10 天前曾從國家 "未知" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-nullbase@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-nullbase@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 近 90 天只有失敗紀錄時沒有比對基準，不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-onlyfail@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-onlyfail@example.com" 在 5 天前曾從國家 "JP" 以 "desktop"、"Windows" 裝置登入失敗
    When 會員 "loc-onlyfail@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-onlyfail@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 以手機號碼登入時，通知寄到會員的 Email
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-phone@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-phone@example.com" 的手機號碼為 "0912345777"
    And 會員 "loc-phone@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "0912345777" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-phone@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信

  Scenario: 通知信含台北時間與兩項處理建議
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-content@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-content@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-content@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-content@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信
    And 該通知信內容應包含目前時間的台北時間表示
    And 該通知信內容應包含 "台北時間"
    And 該通知信內容應包含 "登出所有裝置"
    And 該通知信內容應包含 "重設密碼"

  Scenario: GeoIP 回傳含 HTML 的城市名稱時，通知信不含可執行標記
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-html@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫對 IP "198.51.100.103" 的查詢結果為國家 "JP"、城市 "<html><script>alert(1)</script>"
    And 會員 "loc-html@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-html@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.103" 使用 "Windows Chrome" 登入
    Then 會員 "loc-html@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信
    And 該通知信內容不應包含 "<html>"
    And 該通知信內容不應包含 "<script>"

  Scenario: 本次裝置無法辨識且國家相同，不通知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-nodevice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-nodevice@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-nodevice@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.101" 使用 "無法辨識" 登入
    Then 回應狀態碼應為 200
    And 會員 "loc-nodevice@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信

  Scenario: 通知信只寄給登入的會員本人
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "loc-self@example.com"，密碼為 "P@ssw0rd2026!"
    And 已存在一名狀態為 "Active" 的會員，Email 為 "loc-bystander@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "loc-self@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    And 會員 "loc-bystander@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "loc-self@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    Then 會員 "loc-self@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信
    And 會員 "loc-bystander@example.com" 應收到 0 封主旨為 "新位置登入通知" 的通知信
