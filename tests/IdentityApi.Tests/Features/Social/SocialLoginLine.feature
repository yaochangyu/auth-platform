Feature: 社群登入：LINE 提供者整合
  身為尚未註冊或已註冊的會員
  我希望透過 LINE 帳號登入會員中心與綁定外部身分
  以便在不降低帳號安全標準的前提下快速登入

  # 規格：docs/specs/line-social-login-spec.md；API 契約：docs/specs/identity-api-v1.yaml。
  # LINE Login 的 OpenID Connect Discovery 僅公開 ES256 公鑰（JWKS），換發 Token 須附帶 id_token_key_type=JWK；
  # LINE ID Token 不含 email_verified 聲明，Email 一律視為未驗證、永不自動綁定既有會員。

  Scenario: 僅設定預設端點啟用 LINE，主機可正常啟動並註冊通用 OIDC
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "line"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "line"
    And LINE 應以通用 OIDC 註冊，預設 Issuer 為 "https://access.line.me"，回呼端點為本站的 line 回呼，並要求 openid、email、profile

  Scenario: 未啟用 LINE 時提供者清單不含 line，且開始登入回 404
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "google"
    When 瀏覽器開始以 "line" 社群登入
    Then 回應狀態碼應為 404
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤
    And 回應不應導向任何網址

  Scenario: LINE 以 ES256 與 id_token_key_type=JWK 首次登入（有 Email、無 email_verified）建立未驗證無密碼會員
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 假提供者改用 ES256 簽章並要求 id_token_key_type 為 JWK
    And 假提供者的使用者為 sub "line-1001"、email "line-new@example.com"、無 email_verified、name "王小美"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 最近一次向假提供者發出的 Token 請求應包含 "id_token_key_type" 為 "JWK"
    And 資料庫應有 Email 為 "line-new@example.com" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "王小美"，且沒有設定密碼
    And 該會員應綁定 "line" 社群身分，提供者使用者代號為 "line-1001"
    And 該會員應有 1 筆登入方式為 "line" 的成功登入紀錄

  Scenario: 同時啟用 Google、Microsoft 與 LINE 時，僅 LINE 的 Token 請求會帶 id_token_key_type
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"、"microsoft" 與 "line"
    And 假提供者的使用者為 sub "g-line-guard"、email "google-guard@example.com"、email 已驗證、name "谷歌使用者"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 最近一次向假提供者發出的 Token 請求不應包含 "id_token_key_type"
    Given 假提供者的使用者為 sub "m-line-guard"、email "ms-guard@example.com"、email 已驗證、name "微軟使用者"
    When 瀏覽器以 "microsoft" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 最近一次向假提供者發出的 Token 請求不應包含 "id_token_key_type"
    Given 假提供者的使用者為 sub "l-line-guard"、email "line-guard@example.com"、無 email_verified、name "賴使用者"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 最近一次向假提供者發出的 Token 請求應包含 "id_token_key_type" 為 "JWK"

  Scenario Outline: 同 Email 的既有已驗證會員以 LINE 首次登入永不自動綁定
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "Line-Exists@Example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "<sub >"、email "line-exists@example.com"、<email_verified_state>、name "同信箱訪客"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=line"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "<sub >" 的社群身分

    Examples:
      | sub       | email_verified_state |
      | line-2001 | 無 email_verified    |
      | line-2002 | email 已驗證         |

  Scenario: LINE ID Token 未回傳 Email 時導向補填流程並建立會員
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 假提供者改用 ES256 簽章並要求 id_token_key_type 為 JWK
    And 假提供者的使用者為 sub "line-3001"，沒有 email，name "無信箱賴"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    When 使用者以補填票證送出 Email "line-filled@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "line-filled@example.com"
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "line-filled@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "無信箱賴"，且沒有設定密碼
    And 該會員應綁定 "line" 社群身分，提供者使用者代號為 "line-3001"
    And 該會員應有 1 筆登入方式為 "line" 的成功登入紀錄

  Scenario: LINE ID Token 回傳格式不合法的 Email 時導向補填流程
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 假提供者的使用者為 sub "line-3002"、email "not-an-email"、無 email_verified、name "異常信箱"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "line-3002" 的社群身分

  Scenario: 關閉 Social__Line__RequestEmail 時只請求 openid 與 profile，並銜接補填流程
    Given 初始化測試伺服器，並啟用社群登入提供者 "line" 且設定 "Social:Line:RequestEmail" 為 "false"
    When 瀏覽器開始以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 授權網址的 client_id 應為本站在提供者註冊的 Client ID，response_type 為 "code"，scope 應只包含 "openid"、"profile"，且不含 "email"
    Given 假提供者的使用者為 sub "line-4001"，沒有 email，name "降級賴"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    When 使用者以補填票證送出 Email "line-downgrade@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "line-downgrade@example.com"
    Then 回應狀態碼應為 200
    And Email 為 "line-downgrade@example.com" 的會員應綁定 "line" 社群身分，提供者使用者代號為 "line-4001"

  Scenario: 已登入會員綁定與解除綁定 LINE 外部身分
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "line-mgmt@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "line-5001"、email "another-line@example.com"、無 email_verified、name "綁定賴"
    When 以 Session "甲" 發起綁定 "line"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=line"
    And Email 為 "line-mgmt@example.com" 的會員應綁定 "line" 社群身分，提供者使用者代號為 "line-5001"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    When 以 Session "甲" 解除綁定 "line"，目前密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 204
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=line"

  Scenario: 已綁定 LINE 的會員被停權後，以 LINE 回訪登入被拒
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 假提供者的使用者為 sub "line-6001"、email "line-suspended@example.com"、無 email_verified、name "停權賴"
    And 瀏覽器已以 "line" 社群登入並在提供者端同意
    And 該會員已被停權
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=suspended"
    And 回應不應發行 Session Cookie

  Scenario: LDAP 員工帳號不能以 LINE 登入或發起綁定
    Given 初始化測試伺服器，並啟用社群登入提供者 "line"
    And 資料庫已存在一名 Email 已驗證 的 Active LDAP 員工會員，Email 為 "line-ldap@example.com"
    And 該 LDAP 員工已建立 Session 並記下 Session 為 "員工"
    And 假提供者的使用者為 sub "line-6002"、email "line-ldap@example.com"、無 email_verified、name "員工賴"
    When 瀏覽器以 "line" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=line"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "line-6002" 的社群身分
    When 以 Session "員工" 請求 /api/v1/member/social-identities/line/link?returnUrl=https%3A%2F%2Fmember.1111.com.tw%2Fsecurity
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"
