Feature: 社群登入：拿不到可用 email 時補填並驗證
  身為用社群帳號第一次登入、但提供者沒有給 email 的使用者
  我希望補填自己的 Email 並通過驗證碼確認，才建立會員
  以便沒有 email 也能註冊，又不會讓人用別人的 Email 預先佔用帳號

  # 提供者沒有回傳 email、或回傳的 email 格式不合法（含超過 254 字元）時，回呼不建立會員，
  # 導到登入頁 social=email-required&ticket=…&returnUrl=…（ticket 為 15 分鐘、單次使用的加密票證）。
  # POST /auth/external/complete 寄 6 位數驗證碼到補填的 Email（有效 10 分鐘、每分鐘最多 1 封、錯誤 5 次作廢）；
  # POST /auth/external/complete/verify 驗證通過才建立「Email 已驗證」的無密碼會員、綁定社群身分、發 Session Cookie，ticket 隨即作廢。
  # 票證綁定發起登入的瀏覽器（回呼時設定的 HttpOnly Cookie）；驗證碼雜湊綁定票證與 Email；每張票證與每個目標 Email 每分鐘各只能寄 1 封。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"

  Scenario: 提供者沒有回傳 email，導到補填頁並帶票證，尚不建立會員
    Given 假提供者的使用者為 sub "g-5001"，沒有 email，name "沒有信箱的人"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-5001" 的社群身分

  Scenario: 提供者回報 email 未驗證（Google）且本站沒有同 Email 的會員，建立 Email 未驗證的無密碼會員並登入
    Given 假提供者的使用者為 sub "g-5020"、email "google-unverified@example.com"、email 未驗證、name "未驗證信箱的人"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "google-unverified@example.com" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "未驗證信箱的人"，且沒有設定密碼
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-5020"

  Scenario Outline: 提供者回傳的 email 格式不合法，同樣導到補填頁
    Given 假提供者的使用者為 sub "g-5002"、email "<email>"、email 已驗證、name "怪 Email 會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-5002" 的社群身分

    Examples:
      | email                      |
      | not-an-email               |
      | @example.com               |
      | 超長 Email（共 300 個字元） |

  Scenario: 補填 Email、輸入驗證碼後建立已驗證的無密碼會員並登入
    Given 假提供者的使用者為 sub "g-5003"，沒有 email，name "補填會員"
    And 瀏覽器已以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 使用者以補填票證送出 Email "filled@example.com"
    Then 回應狀態碼應為 202
    And 應寄出一封驗證碼信到 "filled@example.com"
    And 資料庫不應有 Email 為 "filled@example.com" 的會員
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "filled@example.com"
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    And 補填完成回應的 returnUrl 應為 "https://member.1111.com.tw/profile"
    And 資料庫應有 Email 為 "filled@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "補填會員"，且沒有設定密碼
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-5003"
    And 該會員應有 1 筆登入方式為 "google" 的成功登入紀錄
    And 以回應的 Session Cookie 查詢會員資料應回 200，且 email 為 "filled@example.com"

  Scenario: 完成註冊後票證作廢，不能再用同一張票證註冊或寄信
    Given 假提供者的使用者為 sub "g-5004"，沒有 email，name "用過的票證"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證完成註冊，Email 為 "ticket-used@example.com"
    When 使用者以補填票證送出 Email "ticket-used-again@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "ticket-used@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "ticket-used-again@example.com" 的會員
    And Email 為 "ticket-used@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 完成補填後再次用同一個社群帳號登入，直接登入同一位會員
    Given 假提供者的使用者為 sub "g-5005"，沒有 email，name "回訪補填會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證完成註冊，Email 為 "filled-return@example.com"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫中 Email 為 "filled-return@example.com" 的會員應只有 1 位

  Scenario: 提供者沒有給 name 時，顯示名稱取補填 Email 的 @ 前段
    Given 假提供者的使用者為 sub "g-5006"，沒有 email，也沒有 name
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者已以補填票證完成註冊，Email 為 "no-name-person@example.com"
    Then 資料庫應有 Email 為 "no-name-person@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "no-name-person"，且沒有設定密碼

  Scenario Outline: 補填的 Email 已屬於其他會員（已驗證、未驗證、大小寫不同、已停權），改回 202 並寄出已有帳號通知信，不洩漏帳號存在
    Given 已存在一名 Email <verified> 的 <status> 會員，Email 為 "<existing>"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "<sub>"，沒有 email，name "撞信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "<typed>"
    Then 回應狀態碼應為 202
    And 該次補填回應耗時應至少 500 毫秒
    And 不應寄出任何驗證碼信到 "<existing>"
    And 資料庫中應有 1 封寄給 "<existing>" 的已有帳號通知信
    And 寄給 "<existing>" 的已有帳號通知信應含登入與忘記密碼連結且不含驗證碼與帳號狀態
    And 該會員的資料與既有登入方式應完全沒有被改動
    When 使用者以補填票證與驗證碼 "123456" 完成註冊，Email 為 "<typed>"
    Then 回應狀態碼應為 400
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "<sub>" 的社群身分

    Examples:
      | verified | status    | existing                   | typed                      | sub    |
      | 已驗證   | Active    | taken-verified@example.com | taken-verified@example.com | g-5007 |
      | 未驗證   | Active    | taken-unverified@example.com | taken-unverified@example.com | g-5008 |
      | 已驗證   | Active    | Taken-Case@example.com     | taken-case@example.com     | g-5009 |
      | 已驗證   | Suspended | taken-susp@example.com     | taken-susp@example.com     | g-5030 |

  Scenario: 補填已註冊 Email 與未註冊 Email 的回應（含狀態碼、內容、標頭、最短 500ms 耗時、60 秒限流 429 與 6 次錯碼 verify）完全一致
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "enum-taken@example.com"，密碼為 "P@ssw0rd2026!"
    When 分別以不同社群帳號補填已註冊的 "ENUM-TAKEN@example.com" 與未註冊的 "enum-unknown@example.com" 各連續送出 2 次，再於 61 秒後重送並各以錯碼驗證 6 次
    Then 兩者第一次補填回應的狀態碼（202）、內容與標頭（排除 Date）應完全相同，且各自耗時至少 500 毫秒
    And 兩者第二次補填回應的狀態碼（429）、內容（排除 traceId）與標頭（含 Retry-After、排除 Date）應完全相同，且各自耗時至少 500 毫秒
    And 兩者 61 秒後重送皆應為 202，且後續 6 次錯碼驗證的狀態碼（400）、內容（排除 traceId）與標頭（排除 Date）每次皆完全相同
    And 資料庫中應有 2 封寄給 "enum-taken@example.com" 的已有帳號通知信
    And 不應寄出任何驗證碼信到 "enum-taken@example.com"

  Scenario: 改填已註冊 Email 後舊碼失效（M1）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "m1-taken@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-5031"，沒有 email，name "改填已註冊的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "m1-old@example.com"
    And 記下最近寄到 "m1-old@example.com" 的驗證碼為舊碼
    When 時間經過 61 秒
    And 使用者以補填票證送出 Email "m1-taken@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與舊碼完成註冊，Email 為 "m1-old@example.com"
    Then 回應狀態碼應為 400
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "m1-old@example.com" 的會員
    When 使用者以補填票證與舊碼完成註冊，Email 為 "m1-taken@example.com"
    Then 回應狀態碼應為 400
    And 回應不應發行 Session Cookie

  Scenario: 重放回呼取得第二張票證：第一張完成註冊後，第二張填已註冊 Email 仍回 409，不寄任何信（M2）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "m2-taken@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-5032"，沒有 email，name "重放撞信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以第一張補填票證完成註冊，Email 為 "m2-first@example.com"
    When 使用者以補填票證送出 Email "m2-taken@example.com"
    Then 回應狀態碼應為 409
    And 不應寄出任何驗證碼信到 "m2-taken@example.com"
    And 資料庫中應有 0 封寄給 "m2-taken@example.com" 的已有帳號通知信

  Scenario: 已註冊 Email 跨票證 60 秒內限流回 429 並只寄 1 封通知信，滿 61 秒後可重寄（M3）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "m3-taken@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的使用者為 sub "g-5033"，沒有 email，name "甲"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "m3-taken@example.com"
    Then 回應狀態碼應為 202
    And 資料庫中應有 1 封寄給 "m3-taken@example.com" 的已有帳號通知信
    Given 假提供者的使用者為 sub "g-5034"，沒有 email，name "乙"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "M3-TAKEN@example.com"
    Then 回應狀態碼應為 429
    And 回應的 Retry-After 應大於 0 秒
    And 資料庫中應有 1 封寄給 "m3-taken@example.com" 的已有帳號通知信
    When 時間經過 61 秒
    And 使用者以補填票證送出 Email "M3-TAKEN@example.com"
    Then 回應狀態碼應為 202
    And 資料庫中應有 2 封寄給 "m3-taken@example.com" 的已有帳號通知信

  Scenario: 補填的 Email 屬於 Pending 會員，改回 202 並寄出註冊驗證信，不寄通知信與驗證碼信（M6）
    Given 已存在一名 Email 未驗證 的 Pending 會員，Email 為 "m6-pending@example.com"，密碼為 "Attacker@2026!"
    And 假提供者的使用者為 sub "g-5035"，沒有 email，name "待驗證會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "M6-PENDING@example.com"
    Then 回應狀態碼應為 202
    And 該次補填回應耗時應至少 500 毫秒
    And 資料庫中應有 1 封寄給 "m6-pending@example.com" 的註冊驗證信，且連結指向 "/register/complete"
    And 資料庫中應有 0 封寄給 "m6-pending@example.com" 的已有帳號通知信
    And 不應寄出任何驗證碼信到 "m6-pending@example.com"

  Scenario Outline: 補填的 Email 格式不合法，回 400，不寄信
    Given 假提供者的使用者為 sub "g-5010"，沒有 email，name "打錯字的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "<typed>"
    Then 回應狀態碼應為 400

    Examples:
      | typed                       |
      | not-an-email                |
      | @example.com                |
      |                             |
      | 超長 Email（共 300 個字元） |

  Scenario Outline: 票證無效時兩個端點都回 400
    When 使用者以票證 "<ticket>" 送出 Email "x@example.com"
    Then 回應狀態碼應為 400
    When 使用者以票證 "<ticket>" 與驗證碼 "123456" 完成註冊，Email 為 "x@example.com"
    Then 回應狀態碼應為 400

    Examples:
      | ticket              |
      | not-a-real-ticket   |
      | CfDJ8Nothing-valid  |

  Scenario: 票證格式合法（以同一把金鑰保護）但資料庫沒有這張票證，兩個端點都回 400
    When 使用者以格式合法但不存在的票證送出 Email "forged@example.com"
    Then 回應狀態碼應為 400
    When 使用者以格式合法但不存在的票證與驗證碼 "123456" 完成註冊，Email 為 "forged@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "forged@example.com" 的會員

  Scenario: 票證 15 分鐘後過期，即使驗證碼仍有效也回 400（驗證碼 10 分鐘，中途重寄讓它活得比票證久）
    Given 假提供者的使用者為 sub "g-5011"，沒有 email，name "太慢的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "slow@example.com"
    When 時間經過 12 分鐘
    And 使用者以補填票證送出 Email "slow@example.com"
    Then 回應狀態碼應為 202
    When 時間經過 4 分鐘
    And 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "slow@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證送出 Email "slow@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "slow@example.com" 的會員

  Scenario: 驗證碼 10 分鐘後過期，即使票證仍有效也回 400；重寄後可用新碼完成
    Given 假提供者的使用者為 sub "g-5012"，沒有 email，name "慢半拍的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "code-expired@example.com"
    When 時間經過 11 分鐘
    And 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "code-expired@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證送出 Email "code-expired@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "code-expired@example.com"
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie

  Scenario: 驗證碼錯誤回 400，不建立會員、不發 Session，票證仍可用正確的碼完成
    Given 假提供者的使用者為 sub "g-5013"，沒有 email，name "手滑的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "typo-code@example.com"
    When 使用者以補填票證與驗證碼 "000000" 完成註冊，Email 為 "typo-code@example.com"
    Then 回應狀態碼應為 400
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "typo-code@example.com" 的會員
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "typo-code@example.com"
    Then 回應狀態碼應為 200

  Scenario: 驗證碼連續錯誤 4 次還沒作廢，第 5 次輸入正確的碼仍可完成
    Given 假提供者的使用者為 sub "g-5021"，沒有 email，name "差一次的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "four-wrong@example.com"
    When 使用者以補填票證連續 4 次送出錯誤的驗證碼，Email 為 "four-wrong@example.com"
    And 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "four-wrong@example.com"
    Then 回應狀態碼應為 200

  Scenario: 驗證碼連續錯誤 5 次即作廢，之後連正確的碼也不能用；重新寄送後錯誤次數歸零，新碼可用
    Given 假提供者的使用者為 sub "g-5014"，沒有 email，name "亂猜的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "guess@example.com"
    When 使用者以補填票證連續 5 次送出錯誤的驗證碼，Email 為 "guess@example.com"
    And 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "guess@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "guess@example.com" 的會員
    When 時間經過 61 秒
    And 使用者以補填票證送出 Email "guess@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "guess@example.com"
    Then 回應狀態碼應為 200

  Scenario: 驗證時的 Email 與寄送驗證碼的 Email 不同，回 400（不能拿 A 信箱的碼去驗證 B）
    Given 假提供者的使用者為 sub "g-5015"，沒有 email，name "偷換信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "mine@example.com"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "victim@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "victim@example.com" 的會員

  Scenario: 同一張票證一分鐘內改填別的 Email 被限流，不寄信，且 A 信箱的碼不能驗證 B
    Given 假提供者的使用者為 sub "g-5022"，沒有 email，name "改填信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "first-box@example.com"
    When 使用者以補填票證送出 Email "second-box@example.com"
    Then 回應狀態碼應為 429
    And 不應寄出任何驗證碼信到 "second-box@example.com"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "second-box@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "first-box@example.com"
    Then 回應狀態碼應為 200
    And 資料庫應有 Email 為 "first-box@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "改填信箱的人"，且沒有設定密碼

  Scenario: 滿一分鐘後改填別的 Email，A 信箱的舊碼對 A、B 都失效，只有 B 的新碼能驗證 B
    Given 假提供者的使用者為 sub "g-5023"，沒有 email，name "換信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "old-box@example.com"
    And 記下最近寄到 "old-box@example.com" 的驗證碼為舊碼
    When 時間經過 61 秒
    And 使用者以補填票證送出 Email "new-box@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與舊碼完成註冊，Email 為 "old-box@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證與舊碼完成註冊，Email 為 "new-box@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "new-box@example.com"
    Then 回應狀態碼應為 200
    And 資料庫不應有 Email 為 "old-box@example.com" 的會員

  Scenario: 驗證時 Email 的大小寫與前後空白不影響結果
    Given 假提供者的使用者為 sub "g-5024"，沒有 email，name "大小寫的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "Mixed-Case@Example.com"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "  mixed-case@example.com "
    Then 回應狀態碼應為 200
    And 資料庫應有 Email 為 "mixed-case@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "大小寫的人"，且沒有設定密碼

  Scenario: 不同票證在一分鐘內寄到同一個 Email 也會被限流，避免用多張票證對他人信箱狂寄信
    Given 假提供者的使用者為 sub "g-5025"，沒有 email，name "甲"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "shared-box@example.com"
    And 假提供者的使用者為 sub "g-5026"，沒有 email，name "乙"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "SHARED-box@example.com"
    Then 回應狀態碼應為 429
    And 回應的 Retry-After 應大於 0 秒
    And 資料庫不應有 Email 為 "shared-box@example.com" 的會員

  Scenario: 票證綁定發起登入的瀏覽器，票證外洩後由別的瀏覽器使用一律回 400
    Given 假提供者的使用者為 sub "g-5027"，沒有 email，name "被偷票證的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "stolen@example.com"
    When 另一個瀏覽器以同一張補填票證送出 Email "attacker@example.com"
    Then 回應狀態碼應為 400
    When 另一個瀏覽器以同一張補填票證與最近寄到的驗證碼完成註冊，Email 為 "stolen@example.com"
    Then 回應狀態碼應為 400
    And 資料庫不應有 Email 為 "stolen@example.com" 的會員
    And 資料庫不應有提供者使用者代號為 "g-5027" 的社群身分

  Scenario: 重放回呼取得第二張票證：第一張完成註冊後，第二張再補填回 409，不寄信、不重複建立會員
    Given 假提供者的使用者為 sub "g-5028"，沒有 email，name "重放的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以第一張補填票證完成註冊，Email 為 "replay-a@example.com"
    When 使用者以補填票證送出 Email "replay-b@example.com"
    Then 回應狀態碼應為 409
    And 不應寄出任何驗證碼信到 "replay-b@example.com"
    And 資料庫不應有 Email 為 "replay-b@example.com" 的會員
    And Email 為 "replay-a@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 一分鐘內重複寄送回 429 並帶 Retry-After，滿一分鐘後可重寄，舊碼失效
    Given 假提供者的使用者為 sub "g-5016"，沒有 email，name "狂按重寄的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "resend@example.com"
    And 記下最近寄到 "resend@example.com" 的驗證碼為舊碼
    When 使用者以補填票證送出 Email "resend@example.com"
    Then 回應狀態碼應為 429
    And 回應的 Retry-After 應大於 0 秒
    When 時間經過 61 秒
    And 使用者以補填票證送出 Email "resend@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與舊碼完成註冊，Email 為 "resend@example.com"
    Then 回應狀態碼應為 400
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "resend@example.com"
    Then 回應狀態碼應為 200

  Scenario: 驗證前 Email 被別人先註冊走，驗證回 409，不建立會員也不綁定
    Given 假提供者的使用者為 sub "g-5017"，沒有 email，name "慢一步的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "raced@example.com"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "raced@example.com"，密碼為 "P@ssw0rd2026!"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "raced@example.com"
    Then 回應狀態碼應為 409
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "g-5017" 的社群身分
    And 該會員的資料與既有登入方式應完全沒有被改動

  Scenario: 同一張票證並行送出多次驗證，只建立一位會員
    Given 假提供者的使用者為 sub "g-5018"，沒有 email，name "連點的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "parallel@example.com"
    When 使用者以補填票證與最近寄到的驗證碼同時送出 5 次完成註冊，Email 為 "parallel@example.com"
    Then 其中恰有 1 次回應 200，其餘回應 400 或 409
    And 資料庫中 Email 為 "parallel@example.com" 的會員應只有 1 位
    And Email 為 "parallel@example.com" 的會員應只綁定 1 個社群身分

  Scenario: 補填的 Email 屬於 Pending 的 LDAP 員工，回 202 並改寄已有帳號通知信，不核發註冊權杖（#159）
    Given 系統已存在一筆狀態為 Pending 的 LDAP 員工會員，Email 為 "r159-social-ldap@example.com"
    And 假提供者的使用者為 sub "g-5036"，沒有 email，name "撞到員工信箱的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "R159-SOCIAL-LDAP@example.com"
    Then 回應狀態碼應為 202
    And 資料庫中應有 0 封寄給 "r159-social-ldap@example.com" 的註冊驗證信
    And 資料庫中應有 1 封寄給 "r159-social-ldap@example.com" 的已有帳號通知信
    And 不應寄出任何驗證碼信到 "r159-social-ldap@example.com"
    And 資料庫中不應存在 Email 為 "r159-social-ldap@example.com" 的註冊驗證權杖
    And 資料庫中 Email 為 "r159-social-ldap@example.com" 的 LDAP 員工會員狀態應為 "Pending" 且無本機密碼

  Scenario: 多張票證同時補填同一個未註冊 Email（混合大小寫）時，僅 1 次 202、其餘 429，且只寄出 1 封驗證碼信；滿 61 秒後可重寄（#158）
    When 以 5 張不同補填票證同時送出混合大小寫的 Email "race-unreg@example.com" 與 "RACE-UNREG@example.com"
    Then 該 5 次並行補填應恰有 1 次回應 202，其餘回應 429 且 Retry-After 大於 0 秒
    And 應寄出一封驗證碼信到 "race-unreg@example.com"
    When 時間經過 61 秒
    Given 假提供者的使用者為 sub "g-race-after-61s"，沒有 email，name "冷卻後補填"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "race-unreg@example.com"
    Then 回應狀態碼應為 202
    And 應寄出 2 封驗證碼信到 "race-unreg@example.com"

  Scenario: 多張票證同時補填同一個已註冊會員 Email（混合大小寫）時，僅 1 次 202、其餘 429，且只寄出 1 封通知信（#158）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "race-active@example.com"，密碼為 "P@ssw0rd2026!"
    When 以 5 張不同補填票證同時送出混合大小寫的 Email "race-active@example.com" 與 "RACE-ACTIVE@example.com"
    Then 該 5 次並行補填應恰有 1 次回應 202，其餘回應 429 且 Retry-After 大於 0 秒
    And 資料庫中應有 1 封寄給 "race-active@example.com" 的已有帳號通知信
    And 不應寄出任何驗證碼信到 "race-active@example.com"

  Scenario: 票證甲寄 A 後改填 B 被票證冷卻 429 拒絕時，不佔用 B 的冷卻，票證乙仍可寄到 B（T1，#158）
    Given 假提供者的使用者為 sub "g-t1-a"，沒有 email，name "甲"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "t1-a@example.com"
    When 使用者以補填票證送出 Email "t1-b@example.com"
    Then 回應狀態碼應為 429
    Given 假提供者的使用者為 sub "g-t1-b"，沒有 email，name "乙"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "t1-b@example.com"
    Then 回應狀態碼應為 202
    And 應寄出一封驗證碼信到 "t1-b@example.com"

  Scenario: 票證甲寄 A 後票證乙填 A 被目標 Email 冷卻 429 拒絕時，不佔用票證乙自己的冷卻，票證乙可立即改填 B（T2，#158）
    Given 假提供者的使用者為 sub "g-t2-a"，沒有 email，name "甲"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 使用者已以補填票證送出 Email "t2-a@example.com"
    Given 假提供者的使用者為 sub "g-t2-b"，沒有 email，name "乙"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "t2-a@example.com"
    Then 回應狀態碼應為 429
    When 使用者以補填票證送出 Email "t2-b@example.com"
    Then 回應狀態碼應為 202
    And 應寄出一封驗證碼信到 "t2-b@example.com"

  Scenario: Pending 會員先呼叫忘記密碼後，60 秒內補填同一個 Email 仍回 202 並寄出註冊驗證信（T3，#158）
    Given 已存在一名 Email 未驗證 的 Pending 會員，Email 為 "t3-pending@example.com"，密碼為 "Attacker@2026!"
    And 使用者以 Email "t3-pending@example.com" 呼叫忘記密碼 API
    And 假提供者的使用者為 sub "g-t3"，沒有 email，name "待驗證補填"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "t3-pending@example.com"
    Then 回應狀態碼應為 202
    And 資料庫中應有 2 封寄給 "t3-pending@example.com" 的註冊驗證信
