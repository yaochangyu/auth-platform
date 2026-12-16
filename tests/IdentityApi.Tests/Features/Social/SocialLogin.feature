Feature: 社群登入：Google 首次登入自動建立會員
  身為尚未註冊的訪客
  我希望在會員中心登入頁直接以 Google 帳號登入
  以便不必另外設定密碼，就能成為會員並登入

  # 規格：docs/specs/social-login-spec.md；API 契約：docs/specs/identity-api-v1.yaml（Social Login 分組）。
  # 提供者以測試行程內的「假 OIDC 提供者」取代：它提供 Discovery、JWKS、Token 端點，簽發真實簽章的 id_token，
  # 所以 state、nonce、PKCE、簽章與 audience 驗證都走真實流程。
  # 登入頁位置沿用 Auth:MemberLoginUrl（測試環境為 https://member.1111.com.tw/login）。
  # 本張只涵蓋「查無會員、提供者有回 email 且已驗證」的建立情境；回訪登入、自動綁定、2FA、補填 Email 等見後續工單。
  # 實作前提：OpenIddict Client 須同時啟用 redirection endpoint passthrough 與 error passthrough，
  # 失敗情境（state、nonce、簽章、audience、綁定 Cookie、使用者取消）才會由控制器統一導回登入頁。
  # 「換一個瀏覽器回呼被拒」與「登入紀錄記提供者」在後續的回訪登入工單（#98）會以回訪情境再驗證一次，這裡保留首次登入版本。
  # 無密碼的定義為資料庫 password_hash 為 NULL。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"

  Scenario: 登入頁只列出已啟用的提供者
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "google"

  Scenario Outline: 不存在或未啟用的提供者回 404，不導向任何網址
    When 瀏覽器開始以 "<provider>" 社群登入
    Then 回應狀態碼應為 404
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤
    And 回應不應導向任何網址

    Examples:
      | provider  |
      | microsoft |
      | facebook  |

  Scenario: 開始登入會導向假提供者的授權頁，帶上 state、nonce 與 PKCE
    When 瀏覽器開始以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為假提供者的授權端點
    And 授權網址的 client_id 應為本站在提供者註冊的 Client ID，response_type 為 "code"，scope 包含 "openid"、"email"、"profile"
    And 授權網址應帶有 state、nonce，以及 code_challenge_method 為 "S256" 的 code_challenge
    And 授權網址的 redirect_uri 應為本站 "google" 的回呼端點
    And 回應應設定 HttpOnly 的 OpenIddict 關聯 Cookie，用來綁定發起登入的瀏覽器

  Scenario Outline: returnUrl 不在 .1111.com.tw 白名單時回 400，不導向提供者
    When 瀏覽器開始以 "google" 社群登入，returnUrl 為 "<returnUrl>"
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤
    And 回應不應導向任何網址

    Examples:
      | returnUrl                           |
      | https://evil.example.com/steal      |
      | https://member.1111.com.tw.evil.com |
      | //evil.example.com/x                |
      | /\evil.example.com                  |
      | /profile                            |
      | javascript:alert(1)                 |

  Scenario: 沒有帶 returnUrl 時，登入完成後導向會員中心首頁
    Given 假提供者的使用者為 sub "g-1010"、email "social-home@example.com"、email 已驗證、name "首頁會員"
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/"
    And 回應應發行 Session Cookie

  Scenario: 首次以 Google 登入，自動建立無密碼會員並發行 Session
    Given 假提供者的使用者為 sub "g-1001"、email "social-new@example.com"、email 已驗證、name "王小明"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile?tab=security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile?tab=security"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "social-new@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "王小明"，且沒有設定密碼
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-1001"
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "social-new@example.com"

  Scenario: 首次社群登入留下登入紀錄，登入方式為提供者名稱
    Given 假提供者的使用者為 sub "g-1002"、email "social-log@example.com"、email 已驗證、name "林小華"
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 回應狀態碼應為 302
    And 該會員應有 1 筆成功的登入紀錄，登入方式為 "google"，且關聯本次建立的 Session

  Scenario: 提供者沒有回傳名稱時，顯示名稱取 Email 的 @ 之前
    Given 假提供者的使用者為 sub "g-1003"、email "no-name@example.com"、email 已驗證、沒有 name
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 資料庫應有 Email 為 "no-name@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "no-name"，且沒有設定密碼

  Scenario: 提供者回傳的名稱超過顯示名稱長度上限時，截斷為 50 個字
    Given 假提供者的使用者為 sub "g-1004"、email "long-name@example.com"、email 已驗證、name 為 80 個字的字串
    When 瀏覽器以 "google" 社群登入並在提供者端同意
    Then 資料庫應有 Email 為 "long-name@example.com" 的會員，顯示名稱長度為 50

  Scenario: 無密碼會員無法用密碼登入
    Given 假提供者的使用者為 sub "g-1005"、email "no-password@example.com"、email 已驗證、name "無密碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以 Email "no-password@example.com" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"

  Scenario: 無密碼會員以任意「目前密碼」修改密碼，視同目前密碼不正確
    Given 假提供者的使用者為 sub "g-1006"、email "no-password-change@example.com"、email 已驗證、name "無密碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 該會員以目前密碼 "P@ssw0rd2026!" 與新密碼 "N3w@Passw0rd2026" 呼叫修改密碼 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員仍沒有設定密碼

  Scenario: 同一個 Google 帳號的多個並行首次登入，只建立一個會員，每一個都登入成功
    Given 假提供者的使用者為 sub "g-1007"、email "social-race@example.com"、email 已驗證、name "並行會員"
    When 6 個瀏覽器同時以 "google" 社群登入並在提供者端同意
    Then 每個瀏覽器的回呼都應為 302 並導向 returnUrl，且都發行 Session Cookie
    And 資料庫中 Email 為 "social-race@example.com" 的會員應只有 1 位
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-1007"

  Scenario: 本站已有同 email 的會員時，不建立也不綁定，導向登入頁請會員先用原方式登入
    # 自動綁定（雙方 Email 皆已驗證）在 #100 才實作；用「Email 未驗證的待驗證會員」，這個結果在 #100 之後依然成立。
    Given 已存在一名狀態為 "Pending" 的會員，Email 為 "social-exists@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-1009"、email "social-exists@example.com"、email 已驗證、name "同信箱會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-1009" 的社群身分

  Scenario Outline: 提供者回傳不可用的 email 時，不建立會員，導回登入頁
    Given 假提供者的使用者為 sub "g-1008"、email "<email>"、email 已驗證、name "怪 Email 會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-1008" 的社群身分

    Examples:
      | email                      |
      | not-an-email               |
      | @example.com               |
      | 超長 Email（共 300 個字元） |

  Scenario Outline: 回呼被竄改或驗證失敗時，導回登入頁，不建立會員也不發行 Session
    Given 假提供者的使用者為 sub "g-evil"、email "attacker@example.com"、email 已驗證、name "攻擊者"
    When 瀏覽器以 "google" 社群登入，但<狀況>
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "attacker@example.com" 的會員
    And 資料庫不應有提供者使用者代號為 "g-evil" 的社群身分

    Examples:
      | 狀況                                              |
      | 回呼的 state 被改成其他值                         |
      | 回呼沒有帶 state                                  |
      | 提供者簽發的 id_token，其 nonce 與發起時不同      |
      | 提供者簽發的 id_token，其簽章金鑰不在公布的 JWKS 中 |
      | 提供者簽發的 id_token，其 audience 不是本站 Client ID |
      | 回呼的瀏覽器沒有帶發起時的綁定 Cookie             |
      | 使用者在提供者端取消授權                          |
