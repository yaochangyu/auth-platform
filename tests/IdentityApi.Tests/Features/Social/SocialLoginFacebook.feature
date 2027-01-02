@facebook
Feature: 社群登入：Facebook 純 OAuth 2.0 整合與安全邊界
  身為習慣使用 Facebook 的訪客與會員
  我希望能在會員中心以 Facebook 帳號登入、補填 Email 註冊、手動綁定與解除綁定
  同時系統維持純 OAuth 2.0、appsecret_proof、Email 未驗證不自動綁定與 Fail-Closed 安全標準

  # 規格：docs/specs/facebook-social-login-spec.md；工單：#227。
  # 不使用寫死 v16.0 的 OpenIddict 內建整合，統一以通用 OAuth 2.0 靜態設定註冊，
  # 授權請求僅帶 public_profile（及選用 email），換票不要求 id_token，
  # 呼叫 Graph API /me 時以 Bearer Header 傳遞 Access Token、GET 查詢參數帶 fields 與小寫 HMAC-SHA256 appsecret_proof，
  # 並將回應的 id 映射為標準 sub 聲明。

  # ---- 1. 設定註冊與 Fail-Closed ----

  Scenario: 以預設端點啟用 Facebook，預設使用 v22.0 並帶純 OAuth 2.0 參數（不含 OIDC scope 與 PKCE）
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "facebook"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "facebook"
    And Facebook 應以純 OAuth 2.0 註冊，Token 端點為 "https://graph.facebook.com/v22.0/oauth/access_token"，UserInfo 端點為 "https://graph.facebook.com/v22.0/me"
    When 瀏覽器開始以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 Facebook 預設授權端點 "https://www.facebook.com/v22.0/dialog/oauth"
    And Facebook 授權網址的 client_id 應為本站在 Facebook 註冊的 Client ID，response_type 為 "code"，scope 應恰好包含 "public_profile,email"
    And Facebook 授權網址不應包含 OIDC 參數與 scope
    And 授權網址的 redirect_uri 應為本站 "facebook" 的回呼端點
    And 回應應設定 HttpOnly 的 OpenIddict 關聯 Cookie，用來綁定發起登入的瀏覽器

  Scenario: 自訂 GraphApiVersion 時，預設授權端點使用指定版本
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "facebook"，且 GraphApiVersion 為 "v23.0"
    When 瀏覽器開始以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 Facebook 預設授權端點 "https://www.facebook.com/v23.0/dialog/oauth"

  Scenario: 自訂含路徑且無尾斜線的 Facebook Issuer 時，保留路徑前綴組裝端點
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"，GraphApiVersion 為 "v22.0"、Issuer 為 "https://fake-facebook.test/fb"
    When 瀏覽器開始以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 Facebook 預設授權端點 "https://fake-facebook.test/fb/v22.0/dialog/oauth"

  Scenario: 自訂 GraphApiVersion 與無尾斜線 Issuer 時，能正常組裝端點並完成完整登入流程
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"，GraphApiVersion 為 "v23.0"、Issuer 為 "https://fake-facebook.test"
    When 瀏覽器開始以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為假 Facebook 提供者的授權端點
    Given 假 Facebook 提供者的使用者為 id "fb-1002"、email "fb-v23@example.com"、name "自訂版本會員"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "fb-v23@example.com" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "自訂版本會員"，且沒有設定密碼
    And 該會員應綁定 "facebook" 社群身分，提供者使用者代號為 "fb-1002"

  Scenario Outline: Facebook 設定無效時 Fail-Closed 視同未啟用，端點回 404 且日誌不洩漏密鑰
    Given 初始化測試伺服器，並依下表設定 Facebook：
      | Key             | Value             |
      | Enabled         | <enabled>         |
      | ClientId        | <clientId>        |
      | ClientSecret    | <clientSecret>    |
      | GraphApiVersion | <graphApiVersion> |
      | Issuer          | <issuer>          |
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應為空
    When 瀏覽器開始以 "facebook" 社群登入
    Then 回應狀態碼應為 404
    And 回應不應導向任何網址
    And 啟動日誌應包含警告且不應包含設定的 ClientSecret

    Examples:
      | enabled | clientId     | clientSecret | graphApiVersion | issuer                      |
      | true    |              | <SECRET>     | v22.0           | https://fake-facebook.test/ |
      | true    |    "   "     | <SECRET>     | v22.0           | https://fake-facebook.test/ |
      | true    | fb-client-id |              | v22.0           | https://fake-facebook.test/ |
      | true    | fb-client-id |    "   "     | v22.0           | https://fake-facebook.test/ |
      | true    | fb-client-id | <SECRET>     |                 | https://fake-facebook.test/ |
      | true    | fb-client-id | <SECRET>     |     "   "       | https://fake-facebook.test/ |
      | true    | fb-client-id | <SECRET>     | 22.0            | https://fake-facebook.test/ |
      | true    | fb-client-id | <SECRET>     | v22             | https://fake-facebook.test/ |
      | true    | fb-client-id | <SECRET>     | v22.0           | not-a-uri                   |
      | true    | fb-client-id | <SECRET>     | v22.0           | ftp://fake-facebook.test/   |

  Scenario: Facebook Enabled 為 false 搭配有效憑證時，視同未啟用且啟動日誌不含 Facebook 警告
    Given 初始化測試伺服器，並依下表設定 Facebook：
      | Key             | Value                       |
      | Enabled         | false                       |
      | ClientId        | fb-client-id                |
      | ClientSecret    | <SECRET>                    |
      | GraphApiVersion | v22.0                       |
      | Issuer          | https://fake-facebook.test/ |
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應為空
    When 瀏覽器開始以 "facebook" 社群登入
    Then 回應狀態碼應為 404
    And 回應不應導向任何網址
    And 啟動日誌不應包含 Facebook 警告

  # ---- 2. 首次純 OAuth 2.0 登入（無 id_token + /me + appsecret_proof）與不干擾 OIDC ----

  Scenario: 首次以 Facebook 純 OAuth 2.0 登入，呼叫 /me 附帶 Bearer 與 appsecret_proof，建立 Email 未驗證的無密碼會員
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-1001"、email "fb-new@example.com"、name "臉書新會員"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile?tab=security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile?tab=security"
    And 回應應發行 Session Cookie
    And 假 Facebook 提供者的 /me 應以 Bearer Header 呼叫、URL 不含 access_token、fields 為 "id,name,email"，且 appsecret_proof 為正確的小寫 HMAC-SHA256
    And 資料庫應有 Email 為 "fb-new@example.com" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "臉書新會員"，且沒有設定密碼
    And 該會員應綁定 "facebook" 社群身分，提供者使用者代號為 "fb-1001"
    And 該會員應有 1 筆登入方式為 "facebook" 的成功登入紀錄
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "fb-new@example.com"

  Scenario: 同時啟用 Google 與 Facebook 時，既有 OIDC 提供者不受 Facebook 事件干擾
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "facebook"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應依序為 "google"、"facebook"
    Given 假提供者的使用者為 sub "g-fb-coexist"、email "google-coexist@example.com"、email 已驗證、name "Google 會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-fb-coexist"

  # ---- 3. 回訪登入與 2FA ----

  Scenario: 回訪以同一個 Facebook 帳號登入同一位會員並更新最後登入時間
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-2001"、email "fb-return@example.com"、name "臉書回訪"
    And 瀏覽器已以 "facebook" 社群登入並在提供者端同意
    And 時間經過 1 天
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 該會員應只綁定 1 個社群身分
    And 該社群身分的最後登入時間應為目前時間
    And 該會員應有 2 個 Session
    And 該會員應有 2 筆登入方式為 "facebook" 的成功登入紀錄

  Scenario: 啟用 Authenticator 的會員以 Facebook 登入仍須通過第二步，且支援信任裝置
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-3001"、email "fb-tfa@example.com"、name "臉書雙因子"
    And 瀏覽器已以 "facebook" 社群登入並在提供者端同意
    And 該會員已啟用 Authenticator 第二因子
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    When 瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

  # ---- 4. 同 Email 既有會員永不自動綁定 ----

  Scenario: Facebook 回傳的 Email 與本站已驗證會員相同時，永不自動綁定並導回 link-required
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "fb-link-req@example.com"，密碼為 "P@ssw0rd2026!"
    And 假 Facebook 提供者的使用者為 id "fb-4001"、email "fb-link-req@example.com"、name "同信箱臉書"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=facebook"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "fb-4001" 的社群身分
    And 該會員的資料與既有登入方式應完全沒有被改動

  Scenario: Facebook /me 額外回傳 email_verified 為 true 時，仍視為未驗證且永不自動綁定
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "fb-claim-verified@example.com"，密碼為 "P@ssw0rd2026!"
    And 假 Facebook 提供者的使用者為 id "fb-4002"、email "fb-claim-verified@example.com"、name "宣稱已驗證臉書"、且額外回傳 email_verified 為 true
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=facebook"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "fb-4002" 的社群身分

  # ---- 5. 補填 Email 流程（兩種成因與保留網域） ----

  Scenario: RequestEmail 開啟但使用者未提供 Email 時，導向補填 Email 流程並完成註冊
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-5001"、沒有 email、name "無信箱臉書"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    When 使用者以補填票證送出 Email "fb-filled@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "fb-filled@example.com"
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "fb-filled@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "無信箱臉書"，且沒有設定密碼
    And 該會員應綁定 "facebook" 社群身分，提供者使用者代號為 "fb-5001"

  Scenario: RequestEmail 關閉時僅請求 public_profile 與 fields id,name，並導向補填 Email 流程
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"，且 RequestEmail 為 false
    When 瀏覽器開始以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And Facebook 授權網址的 client_id 應為本站在 Facebook 註冊的 Client ID，response_type 為 "code"，scope 應恰好包含 "public_profile"
    Given 假 Facebook 提供者的使用者為 id "fb-5002"、email "should-not-request@example.com"、name "降級模式"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 假 Facebook 提供者的 /me 應以 Bearer Header 呼叫、URL 不含 access_token、fields 為 "id,name"，且 appsecret_proof 為正確的小寫 HMAC-SHA256
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie

  Scenario Outline: Facebook 回傳無效格式或保留網域 Email 時，視為無可用 Email 並導向補填流程
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-5003"、email "<email>"、name "異常信箱"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie

    Examples:
      | email              |
      | not-an-email       |
      | user@void.invalid  |

  # ---- 6. 缺 name 回退 ----

  Scenario: Facebook 未回傳 name 時，顯示名稱退回 Email @ 前段並截斷至 50 字元
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-6001"、email "fb-long-local-part-exceeding-fifty-characters-1234567890@example.com"、沒有 name
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "fb-long-local-part-exceeding-fifty-characters-1234567890@example.com" 的會員，顯示名稱長度為 50

  # ---- 7. 錯誤與異常處理（登入與手動綁定） ----

  Scenario: 登入流程中在 Facebook 授權頁取消同意，導回登入頁 failed
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    When 瀏覽器以 "facebook" 社群登入，但使用者在提供者端取消授權
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie

  Scenario Outline: 登入流程中 Facebook Token 端點或 Graph API /me 異常，統一導回 failed 不回 500
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-7001"、email "fb-fault@example.com"、name "異常測試"
    And 假 Facebook 提供者的錯誤狀態為 "<fault>"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie

    Examples:
      | fault                   |
      | TokenEndpointError      |
      | MeOAuthException        |
      | MeInvalidAppSecretProof |
      | MeMissingId             |
      | MeBlankId               |

  Scenario: Facebook /me 缺少 id 但回傳假 sub 欄位時，仍移除 sub 聲明並導回 failed
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-7003"、email "fb-forged-sub@example.com"、name "偽造sub"
    And 假 Facebook 提供者的錯誤狀態為 "MeMissingIdWithForgedSub"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "forged-fb-sub" 的社群身分

  Scenario: 手動綁定 Facebook 時在提供者端取消授權，導回發起綁定頁 failed
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "fb-bind-cancel@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    When 以 Session "甲" 發起綁定 "facebook"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端取消
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"

  Scenario: 手動綁定 Facebook 時 Graph API /me 發生錯誤，導回發起綁定頁 failed
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "fb-bind-err@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假 Facebook 提供者的使用者為 id "fb-7002"、email "fb-bind-err@example.com"、name "綁定錯誤"
    And 假 Facebook 提供者的錯誤狀態為 "MeOAuthException"
    When 以 Session "甲" 發起綁定 "facebook"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"

  # ---- 8. 綁定管理與安全規則回歸 ----

  Scenario: 會員手動綁定 Facebook、以密碼軟刪除解除綁定，解除後再登入得 link-required
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "fb-mgmt@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假 Facebook 提供者的使用者為 id "fb-8001"、email "fb-mgmt-other@example.com"、name "管理會員"
    When 以 Session "甲" 發起綁定 "facebook"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=facebook"
    And Email 為 "fb-mgmt@example.com" 的會員應綁定 "facebook" 社群身分，提供者使用者代號為 "fb-8001"
    When 以 Session "甲" 解除綁定 "facebook"，目前密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 204
    And 提供者使用者代號為 "fb-8001" 的社群身分應仍為已解除
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=facebook"
    And 回應不應發行 Session Cookie

  Scenario: 被停權的會員以 Facebook 登入被拒，並留下失敗登入紀錄
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 假 Facebook 提供者的使用者為 id "fb-8002"、email "fb-suspended@example.com"、name "停權臉書"
    And 瀏覽器已以 "facebook" 社群登入並在提供者端同意
    And 該會員已被停權
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=suspended"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 筆失敗的登入紀錄，原因為 "member-suspended"，登入方式為 "facebook"

  Scenario: LDAP 員工不能以 Facebook 登入自動綁定，也不能發起手動綁定 Facebook
    Given 初始化測試伺服器，並啟用社群登入提供者 "facebook"
    And 已存在一名 Active 的 LDAP 員工會員，Email 為 "fb-staff@1111.com.tw"
    And 假 Facebook 提供者的使用者為 id "fb-8003"、email "fb-staff@1111.com.tw"、name "員工臉書"
    When 瀏覽器以 "facebook" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=facebook"
    And 回應不應發行 Session Cookie
    Given 以該 LDAP 員工建立已登入 Session 為 "員工甲"
    When 以 Session "員工甲" 嘗試發起綁定 "facebook"，returnUrl 為 "https://member.1111.com.tw/security"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"
