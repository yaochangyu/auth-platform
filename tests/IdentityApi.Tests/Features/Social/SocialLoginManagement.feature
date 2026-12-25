Feature: 社群帳號綁定管理
  身為已登入的會員
  我希望在會員中心看到、綁定與解除社群帳號
  以便掌握有哪些登入方式，並在需要時安全地新增或移除

  # 列表：GET /member/social-identities 回已綁定清單（提供者、綁定時間、最後登入時間）與 hasPassword。
  # 綁定：GET /member/social-identities/{provider}/link 導向提供者；回呼把該社群身分綁到「目前登入的會員」，
  #   302 到 returnUrl 並帶 social=linked&provider=…；沒有指定 returnUrl 時回會員中心首頁。
  #   該社群身分已被任何會員使用（含自己），或同一會員已綁定同一提供者，皆回 social=error&code=already-linked，資料不變。
  #   回呼時登入狀態已不是發起綁定的那位會員（登出、換人）一律 social=error&code=failed，不綁定。
  # 解除：DELETE /member/social-identities/{provider} 需目前密碼（沒有密碼回 400 password-not-set、密碼錯誤回 400 且計入失敗次數），
  #   未綁定回 404。因為解除一定要有密碼，會員解除後必定還能用密碼登入，所以不會有「唯一登入方式」的情況。
  #   解除後該社群帳號立即不能再登入原會員：同一個社群帳號再登入只會得到 link-required（不自動綁定、不建立新會員），
  #   要先以原方式登入、再從會員中心重新綁定。
  # 只有第一方 Cookie 可以呼叫，第三方 Bearer Token 一律 403，未登入 401。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "microsoft"

  Scenario: 查詢已綁定的社群帳號與是否已設定密碼，只列自己的、不列已解除的
    Given 假提供者的使用者為 sub "m-7000"、email "mgmt-list-other@example.com"、email 已驗證、name "別的會員"
    And 瀏覽器已以 "microsoft" 社群登入並在提供者端同意
    And 假提供者的使用者為 sub "g-7001"、email "mgmt-list@example.com"、email 已驗證、name "清單會員"
    And 以另一個瀏覽器以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 查詢已綁定的社群帳號
    Then 回應狀態碼應為 200
    And 已綁定清單應只有 "google"，且帶有綁定時間與最後登入時間，hasPassword 為 false
    When 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 查詢已綁定的社群帳號
    Then 已綁定清單應只有 "google"，且帶有綁定時間與最後登入時間，hasPassword 為 true
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 查詢已綁定的社群帳號
    Then 已綁定清單應為空，hasPassword 為 true

  Scenario: 有密碼的會員綁定 Google，之後可用該 Google 帳號登入同一位會員（提供者的 Email 不必相同）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-link@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7002"、email "another-google-mail@example.com"、email 已驗證、name "另一個信箱"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=google"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 筆有效 Session
    And Email 為 "mgmt-link@example.com" 的會員應只綁定 1 個社群身分
    And Email 為 "mgmt-link@example.com" 的會員應綁定 "google" 社群身分，提供者使用者代號為 "g-7002"
    And 資料庫不應有 Email 為 "another-google-mail@example.com" 的會員
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "mgmt-link@example.com"

  # 回呼自行讀 Cookie（#123）：發起後才升為超級管理員、尚未啟用二階段驗證時，同樣受限。
  Scenario: 發起綁定後升為超級管理員且未啟用二階段驗證，回呼不綁定並導向二階段驗證設定頁
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-2fa@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7090"、email "mgmt-2fa-g@example.com"、email 已驗證、name "升級中"
    When 以 Session "甲" 發起綁定 "google"，提供者同意，但回呼前該會員升為超級管理員
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/two-factor"
    And 提供者使用者代號為 "g-7090" 的社群身分應有 0 筆

  Scenario: 綁定時沒有指定 returnUrl，完成後回會員中心首頁
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-home@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7003"、email "mgmt-home-g@example.com"、email 已驗證、name "首頁"
    When 以 Session "甲" 發起綁定 "google"，沒有 returnUrl，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/?social=linked&provider=google"

  Scenario: 同一個會員可以再綁定另一個提供者
    Given 假提供者的使用者為 sub "g-7004"、email "mgmt-two@example.com"、email 已驗證、name "雙綁定"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 假提供者的使用者為 sub "m-7004"、email "mgmt-two-ms@example.com"、email 已驗證、name "雙綁定微軟"
    When 以 Session "甲" 發起綁定 "microsoft"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=microsoft"
    And Email 為 "mgmt-two@example.com" 的會員應只綁定 2 個社群身分

  Scenario: 要綁定的社群帳號已屬於其他會員，導回並提示，兩邊的資料都不變
    Given 假提供者的使用者為 sub "g-7005"、email "mgmt-owner@example.com"、email 已驗證、name "原擁有者"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-thief@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=already-linked"
    And Email 為 "mgmt-thief@example.com" 的會員應只綁定 0 個社群身分
    And Email 為 "mgmt-owner@example.com" 的會員應只綁定 1 個社群身分

  Scenario Outline: 同一個會員已綁定 Google 時，再綁定同一個或另一個 Google 帳號都被拒絕
    Given 假提供者的使用者為 sub "<firstSub>"、email "<email>"、email 已驗證、name "已綁定的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 假提供者的使用者為 sub "<secondSub>"、email "<secondEmail>"、email 已驗證、name "再綁一次"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=already-linked"
    And Email 為 "<email>" 的會員應只綁定 1 個社群身分
    And Email 為 "<email>" 的會員應綁定 "google" 社群身分，提供者使用者代號為 "<firstSub>"

    Examples:
      | firstSub | secondSub | email                    | secondEmail               |
      | g-7006   | g-7006    | mgmt-same-a@example.com  | mgmt-same-a@example.com   |
      | g-7007   | g-7008    | mgmt-same-b@example.com  | mgmt-same-b2@example.com  |

  Scenario: 綁定回呼時登入狀態已不是發起綁定的那位會員，不綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-b@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的使用者為 sub "g-7009"、email "mgmt-swap@example.com"、email 已驗證、name "換人"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，提供者同意，但回呼時改用 Session "乙"
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"
    And 資料庫不應有提供者使用者代號為 "g-7009" 的社群身分

  Scenario: 綁定回呼時已經登出，不綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-out@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7010"、email "mgmt-logout@example.com"、email 已驗證、name "登出了"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，提供者同意，但回呼時已沒有 Session
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"
    And 資料庫不應有提供者使用者代號為 "g-7010" 的社群身分

  Scenario: 綁定時使用者在提供者端取消，不綁定，導回並提示
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-cancel@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7011"、email "mgmt-cancel-g@example.com"、email 已驗證、name "取消"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端取消
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"
    And 資料庫不應有提供者使用者代號為 "g-7011" 的社群身分

  Scenario Outline: 發起綁定的參數不合法
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "<email>"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    When 以 Session "甲" 請求 <path>
    Then 回應狀態碼應為 <status>

    Examples:
      | email                   | path                                                                               | status |
      | mgmt-bad-a@example.com  | /api/v1/member/social-identities/google/link?returnUrl=https%3A%2F%2Fevil.com      | 400    |
      | mgmt-bad-b@example.com  | /api/v1/member/social-identities/google/link?returnUrl=%2Fprofile                  | 400    |
      | mgmt-bad-c@example.com  | /api/v1/member/social-identities/line/link                                         | 404    |

  Scenario: 解除綁定後該社群帳號立即不能再登入，要重新綁定才可以
    Given 假提供者的使用者為 sub "g-7012"、email "mgmt-unlink@example.com"、email 已驗證、name "解除的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 204
    And Email 為 "mgmt-unlink@example.com" 的會員應只綁定 0 個社群身分
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie
    And 資料庫中 Email 為 "mgmt-unlink@example.com" 的會員應只有 1 位
    When 使用者以 Email "mgmt-unlink@example.com" 密碼 "N3wP@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=google"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

  Scenario: 解除後用另一個信箱的同一個社群帳號登入，也不會建立新會員或自動綁定
    Given 假提供者的使用者為 sub "g-7013"、email "mgmt-unlink2@example.com"、email 已驗證、name "解除的人二"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-7013"、email "brand-new-mail@example.com"、email 已驗證、name "解除的人二"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 資料庫不應有 Email 為 "brand-new-mail@example.com" 的會員

  Scenario: 同時綁定兩個提供者時只解除其中一個，另一個仍可登入
    Given 假提供者的使用者為 sub "g-7014"、email "mgmt-partial@example.com"、email 已驗證、name "部分解除"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 假提供者的使用者為 sub "m-7014"、email "mgmt-partial-ms@example.com"、email 已驗證、name "部分解除微軟"
    And 以 Session "甲" 已綁定 "microsoft"
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 204
    And Email 為 "mgmt-partial@example.com" 的會員應只綁定 "microsoft" 社群身分
    When 瀏覽器以 "microsoft" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

  Scenario: 解除綁定時目前密碼錯誤回 400，不解除，並計入失敗次數
    Given 假提供者的使用者為 sub "g-7015"、email "mgmt-wrongpw@example.com"、email 已驗證、name "密碼打錯"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "Wrong-Passw0rd!"
    Then 回應狀態碼應為 400
    And 回應的錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And Email 為 "mgmt-wrongpw@example.com" 的會員應只綁定 1 個社群身分
    And 該會員的失敗登入次數應為 1

  Scenario: 連續輸錯目前密碼與其他需要密碼的操作共用退避
    Given 假提供者的使用者為 sub "g-7016"、email "mgmt-lock@example.com"、email 已驗證、name "要等待"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 連續 4 次以錯誤的目前密碼解除綁定 "google"
    And 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 429
    And Email 為 "mgmt-lock@example.com" 的會員應只綁定 1 個社群身分
    When 使用者以 Email "mgmt-lock@example.com" 密碼 "N3wP@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 429

  Scenario: 密碼登入停用中不能解除綁定
    Given 假提供者的使用者為 sub "g-7026"、email "mgmt-disabled@example.com"、email 已驗證、name "停用中"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 該會員的密碼登入已停用
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    And Email 為 "mgmt-disabled@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 沒有密碼的會員不能解除綁定，提示先設定密碼
    Given 假提供者的使用者為 sub "g-7017"、email "mgmt-nopw@example.com"、email 已驗證、name "沒密碼"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 400
    And 回應的錯誤類型應為 "https://auth.1111.com.tw/errors/password-not-set"
    And 該會員的失敗登入次數應為 0
    And Email 為 "mgmt-nopw@example.com" 的會員應只綁定 1 個社群身分

  Scenario Outline: 解除一個沒綁定的或不存在的提供者回 404
    Given 假提供者的使用者為 sub "<sub>"、email "<email>"、email 已驗證、name "沒綁微軟"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 解除綁定 "<provider>"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 404
    And Email 為 "<email>" 的會員應只綁定 1 個社群身分

    Examples:
      | sub     | email                       | provider  |
      | g-7018a | mgmt-404-a@example.com      | microsoft |
      | g-7018b | mgmt-404-b@example.com      | line      |

  Scenario: 只能解除自己的綁定，不影響其他會員
    Given 假提供者的使用者為 sub "g-7019"、email "mgmt-mine@example.com"、email 已驗證、name "我的"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-7020"、email "mgmt-theirs@example.com"、email 已驗證、name "別人的"
    And 以另一個瀏覽器以 "google" 社群登入並在提供者端同意
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 204
    And Email 為 "mgmt-theirs@example.com" 的會員應只綁定 1 個社群身分
    And Email 為 "mgmt-mine@example.com" 的會員應只綁定 0 個社群身分

  Scenario Outline: 未登入呼叫綁定管理端點回 401
    When 沒有登入的使用者呼叫 <method> <path>，內容為 <body>
    Then 回應狀態碼應為 401

    Examples:
      | method | path                                          | body                                |
      | GET    | /api/v1/member/social-identities              |                                     |
      | GET    | /api/v1/member/social-identities/google/link  |                                     |
      | DELETE | /api/v1/member/social-identities/google       | {"currentPassword":"P@ssw0rd2026!"} |

  Scenario Outline: 第三方 Bearer Token 呼叫綁定管理端點回 403
    Given 假提供者的使用者為 sub "<sub>"、email "<email>"、email 已驗證、name "第三方"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 該會員以第三方 Bearer Token 呼叫 <method> <path>，內容為 <body>
    Then 回應狀態碼應為 403
    And Email 為 "<email>" 的會員應只綁定 1 個社群身分

    Examples:
      | sub     | email                  | method | path                                          | body                                |
      | g-7021a | mgmt-bt-a@example.com  | GET    | /api/v1/member/social-identities              |                                     |
      | g-7021b | mgmt-bt-b@example.com  | GET    | /api/v1/member/social-identities/google/link  |                                     |
      | g-7021c | mgmt-bt-c@example.com  | DELETE | /api/v1/member/social-identities/google       | {"currentPassword":"N3wP@ssw0rd2026!"} |

  Scenario: 其他會員解除過的社群帳號，可由已登入的會員綁定過來（轉移），之後登入的是新的擁有者
    Given 假提供者的使用者為 sub "g-7030"、email "mgmt-from@example.com"、email 已驗證、name "舊擁有者"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-to@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的使用者為 sub "g-7030"、email "mgmt-to-google@example.com"、email 已驗證、name "新擁有者"
    And 時間經過 60 秒
    When 以 Session "乙" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=google"
    And Email 為 "mgmt-to@example.com" 的會員應只綁定 1 個社群身分
    And Email 為 "mgmt-from@example.com" 的會員應只綁定 0 個社群身分
    And 提供者使用者代號為 "g-7030" 的社群身分應只有 1 筆
    And 提供者使用者代號為 "g-7030" 的社群身分綁定時間應為目前時間，且沒有最後登入時間
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "mgmt-to@example.com"

  Scenario: 解除後換綁同一提供者的另一個帳號，舊的帳號仍不能登入，新的可以
    Given 假提供者的使用者為 sub "g-7031"、email "mgmt-swap-acct@example.com"、email 已驗證、name "換帳號"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-7032"、email "mgmt-swap-acct-2@example.com"、email 已驗證、name "新帳號"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=google"
    When 假提供者的使用者為 sub "g-7031"、email "mgmt-swap-acct@example.com"、email 已驗證、name "換帳號"
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    When 假提供者的使用者為 sub "g-7032"、email "mgmt-swap-acct-2@example.com"、email 已驗證、name "新帳號"
    And 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"

  Scenario: 已解除的社群帳號即使這次沒有提供 email，也不走補填 Email，直接要求先登入再綁定
    Given 假提供者的使用者為 sub "g-7033"、email "mgmt-tombstone@example.com"、email 已驗證、name "解除過的"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-7033"，沒有 email，name "解除過的"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie

  Scenario: 解除後再解除一次回 404；沒帶目前密碼回 400，不解除
    Given 假提供者的使用者為 sub "g-7034"、email "mgmt-twice@example.com"、email 已驗證、name "解除兩次"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 呼叫 DELETE /api/v1/member/social-identities/google，內容為 {}
    Then 回應狀態碼應為 400
    And Email 為 "mgmt-twice@example.com" 的會員應只綁定 1 個社群身分
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 204
    When 以 Session "甲" 解除綁定 "google"，目前密碼為 "N3wP@ssw0rd2026!"
    Then 回應狀態碼應為 404

  Scenario: 兩位會員同時綁定同一個社群帳號，只有一位成功
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-race-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-race-b@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的使用者為 sub "g-7035"、email "mgmt-race-g@example.com"、email 已驗證、name "被搶的帳號"
    When 會員 "甲" 與 "乙" 同時以同一個提供者帳號完成綁定 "google"
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And 提供者使用者代號為 "g-7035" 的社群身分應只有 1 筆

  Scenario: 另一位會員在「查無此社群身分」之後搶先綁定，不會被改綁走
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-steal-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-steal-b@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的使用者為 sub "g-7039"、email "mgmt-steal-g@example.com"、email 已驗證、name "被搶的帳號"
    When 會員 "乙" 綁定 "google" 的回呼停在第一次查詢社群身分之後，此時會員 "甲" 以同一個提供者帳號完成綁定
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And 提供者使用者代號為 "g-7039" 的社群身分應屬於回報綁定成功的會員

  Scenario: 兩位會員同時重新啟用同一個已解除的社群帳號，只有一位成功
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-revive-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7040"、email "mgmt-revive-g@example.com"、email 已驗證、name "解除過的帳號"
    And 以 Session "甲" 已綁定 "google"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "P@ssw0rd2026!"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-revive-b@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    When 會員 "乙" 綁定 "google" 的回呼停在寫入社群身分之前，此時會員 "甲" 以同一個提供者帳號完成綁定
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And 提供者使用者代號為 "g-7040" 的社群身分應屬於回報綁定成功的會員

  Scenario: 同一位會員對同一個社群帳號同時完成兩次綁定，只有一次成功
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-twice-cb@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7041"、email "mgmt-twice-cb-g@example.com"、email 已驗證、name "雙回呼"
    When 會員 "甲" 綁定 "google" 的回呼停在第一次查詢社群身分之後，此時會員 "甲" 以同一個提供者帳號完成綁定
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And 提供者使用者代號為 "g-7041" 的社群身分應屬於回報綁定成功的會員

  Scenario: 重新啟用已解除的社群帳號時，同一會員搶先綁定同提供者的另一個帳號
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-revive-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7042"、email "mgmt-revive-x@example.com"、email 已驗證、name "帳號 X"
    And 以 Session "甲" 已綁定 "google"
    And 以 Session "甲" 已解除綁定 "google"，目前密碼為 "P@ssw0rd2026!"
    When 會員 "甲" 重新綁定 "google" 帳號 "g-7042" 的回呼停在寫入社群身分之前，此時改以帳號 "g-7043" 完成綁定
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And Email 為 "mgmt-revive-other@example.com" 的會員應只綁定 1 個社群身分
    And 提供者使用者代號為 "g-7042" 的社群身分應仍為已解除

  Scenario: 同一位會員同時綁定兩個不同的 Google 帳號，只有一個成功
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-race-c@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7036"、email "mgmt-race-d@example.com"、email 已驗證、name "雙帳號"
    When 會員 "甲" 同時以兩個不同的 "google" 帳號完成綁定，使用者代號為 "g-7036a" 與 "g-7036b"
    Then 恰有 1 個綁定成功，其餘為 already-linked
    And Email 為 "mgmt-race-c@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 回呼網址被別人的瀏覽器打開（沒有發起時的關聯 Cookie），不綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-csrf-a@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-csrf-b@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的使用者為 sub "g-7037"、email "mgmt-csrf-g@example.com"、email 已驗證、name "攻擊者的帳號"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，但回呼由沒有發起過的瀏覽器（Session "乙"）打開
    Then 導向的網址應包含 "social=error&code=failed"
    And 資料庫不應有提供者使用者代號為 "g-7037" 的社群身分

  Scenario: 重放已完成的綁定回呼，不會再綁一次
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-replay@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-7038"、email "mgmt-replay-g@example.com"、email 已驗證、name "重放"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=google"
    When 重放剛才的綁定回呼
    Then 導向的網址應包含 "social=error&code=failed"
    And Email 為 "mgmt-replay@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 會員已停權但 Session 仍在時，綁定回呼不綁定（縱深防禦）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-suspended@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 該會員已被停權但 Session 仍在
    And 假提供者的使用者為 sub "g-7039"、email "mgmt-suspended-g@example.com"、email 已驗證、name "停權"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 資料庫不應有提供者使用者代號為 "g-7039" 的社群身分

  Scenario: 密碼登入停用中仍可發起綁定社群帳號
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "mgmt-lockout@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 該會員的密碼登入已停用
    When 以 Session "甲" 請求 /api/v1/member/social-identities/google/link?returnUrl=https://member.1111.com.tw/security
    Then 回應狀態碼應為 302
