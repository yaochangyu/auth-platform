Feature: 社群登入：同 email 會員的綁定規則與 Microsoft
  身為已用 Email 註冊的會員
  我希望第一次用社群帳號登入時，只有在「確定是同一個人」才自動綁定，否則不被任何人接管帳號
  以便我的帳號不會因為別人的社群帳號而被搶先佔用或接管

  # 自動綁定的唯一條件：提供者保證 email 已驗證，且本站同 email 會員的 Email 也已驗證。
  # Microsoft 的 email 無法確定已驗證（已知的帳號預先佔用風險），一律視為未驗證：永遠不自動綁定，新建會員的 Email 也標記為未驗證。
  # 不能綁定時：不建立、不綁定、不發 Session，導到登入頁 social=link-required&provider=…，既有會員的資料與登入方式完全不動。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "microsoft"

  Scenario: Google 與本站的 Email 都已驗證，自動綁定到既有會員並登入
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-ok@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4001"、email "link-ok@example.com"、email 已驗證、name "社群上的名字"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "link-ok@example.com"
    And 資料庫中 Email 為 "link-ok@example.com" 的會員應只有 1 位
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-4001"
    And 該會員應有 1 筆登入方式為 "google" 的成功登入紀錄
    And 該會員的資料與既有登入方式應完全沒有被改動
    When 使用者以 Email "link-ok@example.com" 密碼 "P@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 本站會員的 Email 尚未驗證時，不綁定、不建立，請會員先用原方式登入
    Given 已存在一名 Email 未驗證 的 Active 會員，Email 為 "link-unverified-local@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4002"、email "link-unverified-local@example.com"、email 已驗證、name "搶註者"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-4002" 的社群身分
    And 該會員不應有任何 Session、登入紀錄與社群身分
    And 該會員的資料與既有登入方式應完全沒有被改動

  Scenario: Google 回報的 Email 未驗證時，即使本站會員已驗證也不綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-unverified-google@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4003"、email "link-unverified-google@example.com"、email 未驗證、name "冒用者"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-4003" 的社群身分
    And 該會員不應有任何 Session、登入紀錄與社群身分
    And 該會員的資料與既有登入方式應完全沒有被改動

  Scenario: Microsoft 的 Email 一律視為未驗證，即使提供者宣稱已驗證，也永遠不自動綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-microsoft@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "m-4001"、email "link-microsoft@example.com"、email 已驗證、name "Microsoft 使用者"
    When 瀏覽器以 "microsoft" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=microsoft"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "m-4001" 的社群身分
    And 該會員不應有任何 Session、登入紀錄與社群身分
    And 該會員的資料與既有登入方式應完全沒有被改動

  Scenario: Microsoft 首次登入且本站沒有同 Email 的會員，建立 Email 未驗證的無密碼會員
    Given 假提供者的使用者為 sub "m-4002"、email "ms-new@example.com"、email 已驗證、name "微軟新會員"
    When 瀏覽器以 "microsoft" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "ms-new@example.com" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "微軟新會員"，且沒有設定密碼
    And 該會員應綁定 "microsoft" 社群身分，提供者使用者代號為 "m-4002"
    And 該會員應有 1 筆登入方式為 "microsoft" 的成功登入紀錄

  Scenario: 自動綁定後，同一個社群帳號回訪不再比對 Email，直接登入同一位會員
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-return@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4004"、email "link-return@example.com"、email 已驗證、name "回訪會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 假提供者的使用者為 sub "g-4004"、email "changed-after-link@example.com"、email 已驗證、name "回訪會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "link-return@example.com"
    And 資料庫不應有 Email 為 "changed-after-link@example.com" 的會員

  Scenario: 自動綁定的會員已啟用 Authenticator，仍須通過第二步
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-tfa@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員已啟用 Authenticator 第二因子
    And 假提供者的使用者為 sub "g-4005"、email "link-tfa@example.com"、email 已驗證、name "雙因子會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-4005"

  Scenario: 同一個 Google 帳號的多個並行首次登入，同 Email 會員自動綁定也只綁定一次
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-race@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4006"、email "link-race@example.com"、email 已驗證、name "並行綁定"
    When 6 個瀏覽器同時以 "google" 社群登入並在提供者端同意
    Then 每個瀏覽器的回呼都應為 302 並導向 returnUrl，且都發行 Session Cookie
    And 該會員應只綁定 1 個社群身分
    And 該會員應有 6 筆登入方式為 "google" 的成功登入紀錄

  Scenario: 比對 Email 不分大小寫，同一個人不會變成兩個會員
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "Link-Case@Example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4007"、email "link-case@example.com"、email 已驗證、name "大小寫會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫不應有 Email 為 "link-case@example.com" 的會員
    And Email 為 "Link-Case@Example.com" 的會員應只綁定 1 個社群身分

  Scenario: 被停權的同 Email 會員，不綁定也不能登入
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-suspended@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員已被停權
    And 假提供者的使用者為 sub "g-4008"、email "link-suspended@example.com"、email 已驗證、name "停權者"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=suspended"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-4008" 的社群身分

  Scenario: 密碼登入停用中的同 Email 會員，仍可自動綁定並登入
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-locked@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員的密碼登入已停用
    And 假提供者的使用者為 sub "g-4009"、email "link-locked@example.com"、email 已驗證、name "停用者"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And Email 為 "link-locked@example.com" 的會員應綁定 "google" 社群身分，提供者使用者代號為 "g-4009"
    And 該會員的密碼登入應仍為停用

  Scenario: 會員已綁定同一提供者的另一個帳號時，同 Email 的新帳號不能再綁定（防止 Email 回收後被接管）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "link-recycled@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-4010-old"、email "link-recycled@example.com"、email 已驗證、name "舊帳號"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 假提供者的使用者為 sub "g-4010-new"、email "link-recycled@example.com"、email 已驗證、name "新帳號"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=google"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-4010-new" 的社群身分
    And 該會員應有 1 個社群身分

  Scenario: 登入頁依固定順序列出已啟用的提供者
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應依序為 "google"、"microsoft"
