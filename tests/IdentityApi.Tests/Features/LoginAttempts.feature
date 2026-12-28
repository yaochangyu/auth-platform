Feature: 登入紀錄與地理位置
  身為會員
  我希望每次找得到會員的登入嘗試（含失敗）都被記錄，並能查看近 90 天的紀錄
  以便發現帳號是否有陌生的登入或試圖闖入

  # 紀錄範圍：只記錄「找得到會員」的嘗試（Email 或手機對應到既有會員）；帳號不存在的嘗試沒有擁有者，不記錄。
  # IP 為受信任反向代理解析後的客戶端 IP（#62）；測試中以受信任代理（203.0.113.9）轉送 X-Forwarded-For。
  # 地理位置由 IGeoIpLookup 接縫提供，測試以固定結果取代；查不到時國家與城市為 null（前端顯示「未知」）。

  Background:
    Given 初始化測試伺服器

  Scenario: 成功登入記錄時間、方式、完整 IP、地點、裝置，並關聯登入建立的 Session
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-ok@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫對 IP "203.0.113.50" 的查詢結果為國家 "TW"、城市 "Taipei"
    When 會員 "history-ok@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.50" 登入
    Then 回應狀態碼應為 200
    And 該會員應有 1 筆登入紀錄
    And 最新一筆登入紀錄應為成功，登入方式為 "password"，發生時間為目前時間
    And 最新一筆登入紀錄的 IP 應為 "203.0.113.50"，國家為 "TW"，城市為 "Taipei"
    And 最新一筆登入紀錄應關聯該會員唯一的 Session

  Scenario Outline: 依 User-Agent 解析裝置類型、作業系統與瀏覽器
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-ua@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "history-ua@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.51" 以 User-Agent "<UA>" 登入
    Then 最新一筆登入紀錄的裝置應為 "<裝置>"，作業系統為 "<系統>"，瀏覽器為 "<瀏覽器>"

    Examples:
      | UA                                                                                                                    | 裝置    | 系統    | 瀏覽器  |
      | Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36           | desktop | Windows | Chrome  |
      | Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36 Edg/126.0 | desktop | Windows | Edge    |
      | Mozilla/5.0 (Macintosh; Intel Mac OS X 14_5) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Safari/605.1.15    | desktop | macOS   | Safari  |
      | Mozilla/5.0 (X11; Linux x86_64; rv:127.0) Gecko/20100101 Firefox/127.0                                                | desktop | Linux   | Firefox |
      | Mozilla/5.0 (iPhone; CPU iPhone OS 17_5 like Mac OS X) AppleWebKit/605.1.15 (KHTML, like Gecko) Version/17.5 Mobile/15E148 Safari/604.1 | mobile  | iOS     | Safari  |
      | Mozilla/5.0 (Linux; Android 14; Pixel 8) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Mobile Safari/537.36     | mobile  | Android | Chrome  |
      | Mozilla/5.0 (Linux; Android 14; SM-X710) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0 Safari/537.36            | tablet  | Android | Chrome  |
      |                                                                                                                       | unknown | unknown | unknown |

  Scenario: 密碼錯誤記為失敗
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-wrong@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "history-wrong@example.com" 以密碼 "Wrong-P@ssw0rd!" 從 IP "203.0.113.52" 登入
    Then 回應狀態碼應為 401
    And 該會員應有 1 筆登入紀錄
    And 最新一筆登入紀錄應為失敗，原因為 "invalid-password"
    And 最新一筆登入紀錄不應關聯任何 Session

  Scenario: 退避等待中的嘗試也記為失敗
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-locked@example.com"，密碼為 "P@ssw0rd2026!"
    And 從 IP "203.0.113.53" 以錯誤密碼登入 "history-locked@example.com" 4 次
    # 紀錄只依發生時間排序：推進 1 秒（仍在等待中），「最新一筆」才確定是這次嘗試。
    And 時間經過 1 秒
    When 會員 "history-locked@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.53" 登入
    Then 回應狀態碼應為 429
    And 最新一筆登入紀錄應為失敗，原因為 "backoff"

  Scenario Outline: 密碼正確但帳號無法登入時記為失敗
    Given 已存在一名狀態為 "<狀態>" 的會員，Email 為 "<Email>"，密碼為 "P@ssw0rd2026!"
    When 會員 "<Email>" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.54" 登入
    Then 回應狀態碼應為 <狀態碼>
    And 最新一筆登入紀錄應為失敗，原因為 "<原因>"
    And 最新一筆登入紀錄不應關聯任何 Session

    Examples:
      | 狀態      | Email                          | 狀態碼 | 原因              |
      | Pending   | history-pending@example.com    | 401    | member-not-active |
      | Suspended | history-suspended@example.com  | 403    | member-suspended  |

  Scenario: 帳號不存在的登入嘗試沒有擁有者，不記錄
    When 會員 "history-nobody@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.55" 登入
    Then 回應狀態碼應為 401
    And 資料庫中不應有帳號 "history-nobody@example.com" 也不應有來源 IP 為 "203.0.113.55" 的登入紀錄

  Scenario: 地理位置查不到時登入照常成功，地點為未知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-nogeo@example.com"，密碼為 "P@ssw0rd2026!"
    When 會員 "history-nogeo@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.56" 登入
    Then 回應狀態碼應為 200
    And 最新一筆登入紀錄應為成功，登入方式為 "password"，發生時間為目前時間
    And 最新一筆登入紀錄的國家與城市應為未知

  Scenario: 地理位置資料庫檔案不存在時登入照常成功，地點為未知
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-nofile@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫檔案不存在
    When 會員 "history-nofile@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.57" 登入
    Then 回應狀態碼應為 200
    And 最新一筆登入紀錄應為成功，登入方式為 "password"，發生時間為目前時間
    And 最新一筆登入紀錄的國家與城市應為未知

  Scenario: 會員查詢自己的登入紀錄，依時間由新到舊並顯示完整 IP
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-view@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫對 IP "203.0.113.60" 的查詢結果為國家 "TW"、城市 "Taipei"
    And 地理位置資料庫對 IP "198.51.100.61" 的查詢結果為國家 "JP"、城市 "Tokyo"
    And 會員 "history-view@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.60" 登入
    And 時間經過 5 分鐘
    And 會員 "history-view@example.com" 以密碼 "Wrong-P@ssw0rd!" 從 IP "198.51.100.61" 登入
    When 該會員攜帶登入取得的 Session Cookie 查詢登入紀錄
    Then 回應狀態碼應為 200
    And 回應的登入紀錄結果由新到舊依序應為 "失敗、成功"
    And 回應的第 1 筆登入紀錄應為失敗，原因為 "invalid-password"，完整 IP 為 "198.51.100.61"，國家代碼為 "JP"，城市為 "Tokyo"
    And 回應的第 2 筆登入紀錄應為成功，完整 IP 為 "203.0.113.60"，國家代碼為 "TW"，城市為 "Taipei"

  # 清除作業在背景執行；測試 factory 預設停用該 Worker（共用資料庫、假時鐘互相影響），由清除情境手動啟動。

  Scenario: 登入紀錄只回傳近 90 天
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-90@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "history-90@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.62" 登入
    And 該會員有一筆 89 天前的登入紀錄
    And 該會員有一筆 91 天前的登入紀錄
    When 該會員攜帶登入取得的 Session Cookie 查詢登入紀錄
    Then 回應狀態碼應為 200
    And 回應的登入紀錄應共 2 筆

  Scenario: 登入紀錄最多回傳最新的 100 筆
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-cap@example.com"，密碼為 "P@ssw0rd2026!"
    And 地理位置資料庫對 IP "203.0.113.64" 的查詢結果為國家 "TW"、城市 "Taipei"
    And 會員 "history-cap@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.64" 登入
    And 該會員有 100 筆 10 天前的登入紀錄
    When 該會員攜帶登入取得的 Session Cookie 查詢登入紀錄
    Then 回應狀態碼應為 200
    And 回應的登入紀錄應共 100 筆
    And 回應的第 1 筆登入紀錄應為成功，完整 IP 為 "203.0.113.64"，國家代碼為 "TW"，城市為 "Taipei"

  Scenario: 以手機號碼登入同樣記錄
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-phone@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員的手機號碼為 "0912345001"
    And 地理位置資料庫對 IP "203.0.113.65" 的查詢結果為國家 "TW"、城市 "Taipei"
    When 該會員以手機號碼 "0912345001" 與密碼 "Wrong-P@ssw0rd!" 從 IP "203.0.113.65" 登入
    Then 回應狀態碼應為 401
    And 最新一筆登入紀錄應為失敗，原因為 "invalid-password"
    And 最新一筆登入紀錄的 IP 應為 "203.0.113.65"，國家為 "TW"，城市為 "Taipei"

  Scenario: 看不到其他會員的登入紀錄
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-mine@example.com"，密碼為 "P@ssw0rd2026!"
    And 已存在一名狀態為 "Active" 的會員，Email 為 "history-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "history-other@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.99" 登入
    And 會員 "history-mine@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "203.0.113.63" 登入
    When 該會員攜帶登入取得的 Session Cookie 查詢登入紀錄
    Then 回應的登入紀錄應共 1 筆
    And 回應的登入紀錄不應包含 IP "198.51.100.99"

  Scenario: 未登入不能查詢登入紀錄
    When 未攜帶 Session Cookie 查詢登入紀錄
    Then 回應狀態碼應為 401

  Scenario: 第三方 Bearer Token 不能查詢登入紀錄
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-bearer@example.com"，密碼為 "P@ssw0rd2026!"
    When 該會員改以含 "profile" 範疇的 Bearer Token 查詢登入紀錄
    Then 回應狀態碼應為 403

  Scenario: 背景作業清除超過 90 天的登入紀錄，保留 90 天內的
    Given 已存在一名狀態為 "Active" 的會員，Email 為 "history-purge@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員有一筆 80 天前的登入紀錄
    And 該會員有一筆 100 天前的登入紀錄
    And 另一位會員 "history-purge-other@example.com" 有一筆 100 天前的登入紀錄
    When 登入紀錄清除作業的排程時間到來
    Then 該會員在資料庫中應只剩 1 筆登入紀錄
    And 另一位會員 "history-purge-other@example.com" 在資料庫中應沒有登入紀錄
