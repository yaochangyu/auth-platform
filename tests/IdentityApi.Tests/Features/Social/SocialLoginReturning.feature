Feature: 社群登入：回訪登入與登入安全
  身為已用社群帳號註冊的會員
  我希望回訪時一鍵登入，並且和密碼登入受到同樣的安全保護
  以便社群登入不會成為繞過停權與異常通知的後門

  # 登入後處理（停權、登入紀錄、新位置通知）與密碼登入共用同一套規則；密碼退避與停用不影響社群登入；2FA 見 SocialLoginTwoFactor.feature。
  # 失敗一律導回登入頁 social=error&code=…，不發行 Session Cookie。
  # 發起登入時 returnUrl 的白名單與 state／nonce／綁定瀏覽器已在 SocialLogin.feature 驗證；
  # 回呼時 returnUrl 取自 state 權杖（無法由瀏覽器竄改），程式仍再驗一次白名單作為縱深防禦。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"

  Scenario: 回訪以同一個社群帳號登入同一位會員，並更新最後登入時間
    Given 假提供者的使用者為 sub "g-2001"、email "returning@example.com"、email 已驗證、name "回訪會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 時間經過 1 天
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 該會員應只綁定 1 個社群身分
    And 該社群身分的最後登入時間應為目前時間
    And 該會員應有 2 個 Session
    And 該會員應有 2 筆登入方式為 "google" 的成功登入紀錄

  Scenario: 社群登入成功後，與密碼登入一樣清除失敗計數
    Given 假提供者的使用者為 sub "g-2008"、email "clear-counter@example.com"、email 已驗證、name "清除計數會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已累積 4 次失敗登入
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應應發行 Session Cookie
    And 該會員的失敗登入次數應為 0

  Scenario: 提供者回報的 email 之後有變動，仍以社群身分辨認同一位會員
    Given 假提供者的使用者為 sub "g-2002"、email "before-change@example.com"、email 已驗證、name "改信箱會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 假提供者的使用者為 sub "g-2002"、email "after-change@example.com"、email 已驗證、name "改信箱會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫不應有 Email 為 "after-change@example.com" 的會員

  Scenario: 同一瀏覽器以社群登入另一個帳號，撤銷前一個 Session
    Given 會員甲已在瀏覽器 X 以密碼登入
    And 假提供者的使用者為 sub "g-2020"、email "switch-social@example.com"、email 已驗證、name "社群切換會員"
    When 瀏覽器 X 以 "google" 社群登入並在提供者端同意
    Then 回應應發行 Session Cookie
    And 會員甲在瀏覽器 X 的 Session 應已撤銷

  Scenario Outline: 密碼退避或停用中的會員仍可用社群登入
    Given 假提供者的使用者為 sub "<sub>"、email "<email>"、email 已驗證、name "受限會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And <狀態>
    And 以該會員的 Email 與密碼自瀏覽器所用的 IP 登入應回應 <密碼登入>
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

    Examples:
      | sub    | email                | 狀態                   | 密碼登入 |
      | g-2003 | locked@example.com   | 該會員正在登入退避中   | 429      |
      | g-2004 | disabled@example.com | 該會員的密碼登入已停用 | 403      |

  Scenario: 社群登入成功不解除密碼登入停用
    Given 假提供者的使用者為 sub "g-2014"、email "still-disabled@example.com"、email 已驗證、name "停用會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員的密碼登入已停用
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應應發行 Session Cookie
    And 該會員的密碼登入應仍為停用

  Scenario: 被停權的會員以社群登入被拒，並留下失敗紀錄
    Given 假提供者的使用者為 sub "g-2005"、email "suspended@example.com"、email 已驗證、name "停權會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已被停權
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=suspended"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 筆失敗的登入紀錄，原因為 "member-suspended"，登入方式為 "google"

  Scenario: 從新國家以社群登入，寄出新位置登入通知
    Given 地理位置資料庫對 IP "198.51.100.102" 的查詢結果為國家 "JP"、城市 "Tokyo"
    And 假提供者的使用者為 sub "g-2006"、email "new-location@example.com"、email 已驗證、name "出國會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 會員 "new-location@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    And 瀏覽器從 IP "198.51.100.102" 使用 "Windows Chrome" 連線
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應應發行 Session Cookie
    And 會員 "new-location@example.com" 應收到 1 封主旨為 "新位置登入通知" 的通知信
    And 該通知信內容應包含 "JP"

  Scenario: 回訪時換一個瀏覽器回呼被拒，不發 Session
    Given 假提供者的使用者為 sub "g-2009"、email "other-browser@example.com"、email 已驗證、name "換瀏覽器會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 瀏覽器以 "google" 社群登入，但回呼的瀏覽器沒有帶發起時的綁定 Cookie
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 個 Session

  Scenario: 重放同一個回呼被拒，不會多建立 Session
    Given 假提供者的使用者為 sub "g-2007"、email "replay@example.com"、email 已驗證、name "重放會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 瀏覽器重放剛才的社群登入回呼
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 個 Session
