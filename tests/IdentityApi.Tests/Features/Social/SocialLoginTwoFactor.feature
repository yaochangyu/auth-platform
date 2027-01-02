Feature: 社群登入：二階段驗證
  身為已啟用二階段驗證（2FA）的會員
  我希望用社群帳號登入時，仍須通過我自己開啟的第二因子
  以便社群登入不會成為繞過 2FA 的後門

  # 社群登入驗證的是「你是誰」，不取代會員自己開啟的第二因子。
  # 回呼端點不發 Session Cookie，改 302 到登入頁並帶 social=two-factor、challengeToken（沿用既有 5 分鐘單次票證）與 returnUrl；
  # 前端再呼叫既有的 POST /api/v1/auth/login/two-factor，成功才建立 Session。
  # 第二因子的失敗計數與退避與密碼登入共用同一組；帶有效 trusted_device Cookie 時略過第二步。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"

  Scenario: 啟用 Authenticator 的會員，社群登入先不發 Session，通過第二步才登入
    Given 假提供者的使用者為 sub "g-3001"、email "tfa-totp@example.com"、email 已驗證、name "TOTP 會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 個 Session
    When 瀏覽器以 Authenticator 目前的驗證碼完成第二步
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    And 第二步回應的 returnUrl 應為 "https://member.1111.com.tw/profile"
    And 該會員應有 2 個 Session
    And 該會員應有 1 筆登入方式為 "two-factor" 的成功登入紀錄

  Scenario: 第二步輸入錯誤的驗證碼，不發 Session
    Given 假提供者的使用者為 sub "g-3002"、email "tfa-wrong@example.com"、email 已驗證、name "錯誤碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 瀏覽器以錯誤的驗證碼完成第二步
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 個 Session

  Scenario: 沒有指定 returnUrl 時，登入頁網址不帶 returnUrl
    Given 假提供者的使用者為 sub "g-3003"、email "tfa-no-return@example.com"、email 已驗證、name "無回跳會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且沒有 returnUrl
    And 回應不應發行 Session Cookie

  Scenario: 啟用 Email 驗證碼的會員，寄碼後以驗證碼完成第二步
    Given 假提供者的使用者為 sub "g-3004"、email "tfa-email@example.com"、email 已驗證、name "Email 碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Email 驗證碼第二因子
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 瀏覽器要求寄送 Email 驗證碼
    Then 回應狀態碼應為 204
    When 瀏覽器以最近寄到的 Email 驗證碼完成第二步
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie

  Scenario: 勾選信任此裝置完成第二步後，下次社群登入略過第二步
    Given 假提供者的使用者為 sub "g-3005"、email "tfa-trusted@example.com"、email 已驗證、name "信任裝置會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    And 瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

  Scenario: 信任裝置 Cookie 過期後，社群登入重新要求第二步
    Given 假提供者的使用者為 sub "g-3007"、email "tfa-expired@example.com"、email 已驗證、name "過期信任會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    And 瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置
    And 時間經過 31 天
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie

  Scenario: 第二步的失敗與密碼登入共用同一組退避
    Given 假提供者的使用者為 sub "g-3006"、email "tfa-lock@example.com"、email 已驗證、name "退避會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 使用者以 Email "tfa-lock@example.com" 密碼 "Wrong@Passw0rd1" 呼叫登入 API
    And 使用者以 Email "tfa-lock@example.com" 密碼 "Wrong@Passw0rd1" 呼叫登入 API
    And 使用者以 Email "tfa-lock@example.com" 密碼 "Wrong@Passw0rd1" 呼叫登入 API
    And 瀏覽器連續 1 次以錯誤的驗證碼完成第二步
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒
    When 瀏覽器連續 1 次以錯誤的驗證碼完成第二步
    Then 回應狀態碼應為 429

  Scenario: 停用期間第二步跨 IP 累計失敗 10 次即暫停，新票證與寄碼也被拒
    Given 假提供者的使用者為 sub "g-3012"、email "tfa-suspend@example.com"、email 已驗證、name "停用會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 該會員已啟用 Email 驗證碼第二因子
    And 該會員的密碼登入已停用
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    When 瀏覽器從 9 個不同 IP 各以錯誤的驗證碼完成第二步
    Then 每次回應狀態碼皆為 400
    When 瀏覽器從 IP "203.0.113.160" 以錯誤的驗證碼完成第二步
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    When 瀏覽器以 Authenticator 目前的驗證碼完成第二步
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-challenge-invalid"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    And 瀏覽器以 Authenticator 目前的驗證碼完成第二步
    Then 回應狀態碼應為 403
    And 回應不應發行 Session Cookie
    When 瀏覽器要求寄送 Email 驗證碼
    Then 回應狀態碼應為 403

  Scenario: 社群登入 2FA 回呼依會員實際啟用狀態帶入可用方式與預設方式
    Given 假提供者的使用者為 sub "g-3013"、email "tfa-methods-totp@example.com"、email 已驗證、name "僅 TOTP 會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有可用二階段方式 "totp,recovery-code" 與預設方式 "totp"

    Given 假提供者的使用者為 sub "g-3014"、email "tfa-methods-email@example.com"、email 已驗證、name "僅 Email 會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Email 驗證碼第二因子
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有可用二階段方式 "email-otp,recovery-code" 與預設方式 "email-otp"

    Given 假提供者的使用者為 sub "g-3015"、email "tfa-methods-both@example.com"、email 已驗證、name "雙 2FA 會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    And 該會員已啟用 Email 驗證碼第二因子
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有可用二階段方式 "totp,email-otp,recovery-code" 與預設方式 "totp"
