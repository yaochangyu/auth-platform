Feature: 社群登入：Apple form_post 登入、首次姓名、票證核銷與安全防禦
  身為使用 Apple 帳號的訪客或會員
  我希望透過安全的 form_post 與同站單次票證完成登入
  以便維持全站 CSRF 防護、保留首次授權姓名並防止重放與個資外洩

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "apple"

  Scenario: 首次 Apple form_post 登入，驗證 ES256 client_secret、303 安全標頭、同站 GET 核銷與首次姓名
    Given 假提供者的 Apple 使用者為 sub "a-1001"、email "apple-new@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 "https://member.1111.com.tw/profile?tab=security"，首次授權 user 為 {"name":{"firstName":"小明","lastName":"王"},"email":"apple-new@example.com"}
    Then 回應狀態碼應為 303
    And 假提供者應已驗證過 ES256 client_secret JWT
    And 導向的網址應為同站 Apple 完成端點，且不含 email 或 sub 等個資
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    When 瀏覽器跟隨 303 完成同站 GET 回呼
    Then 回應狀態碼應為 302
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 導向的網址應為 "https://member.1111.com.tw/profile?tab=security"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "apple-new@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "小明 王"，且沒有設定密碼
    And 該會員應綁定 "apple" 社群身分，提供者使用者代號為 "a-1001"
    And 該會員應有 1 筆成功的登入紀錄，登入方式為 "apple"，且關聯本次建立的 Session
    And 日誌不應包含剛才的 Apple 完成票證原文

  Scenario: 沒有帶 returnUrl 時，Apple 登入完成後導向會員中心首頁
    Given 假提供者的 Apple 使用者為 sub "a-1002"、email "apple-home@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "(無)"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/"
    And 回應應發行 Session Cookie

  Scenario: 首次授權 user 姓名超過 50 字元時截斷為 50 個字
    Given 假提供者的 Apple 使用者為 sub "a-1003"、email "apple-long@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"超長名字超長名字超長名字超長名字超長名字超長名字超長名字","lastName":"超長姓氏超長姓氏超長姓氏超長姓氏超長姓氏超長姓氏超長姓氏"}}
    Then 資料庫應有 Email 為 "apple-long@example.com" 的會員，顯示名稱長度為 50

  Scenario Outline: 表單 user 缺失或畸形 JSON 時容錯略過，退回 Email @ 前綴且不中斷登入
    Given 假提供者的 Apple 使用者為 sub "a-1004"、email "fallback-name@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 <user>
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 資料庫應有 Email 為 "fallback-name@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "fallback-name"，且沒有設定密碼

    Examples:
      | user            |
      | (無)            |
      | {not-json       |
      | []              |
      | null            |
      | {"name":"bad"}  |
      | {"name":{}}     |

  Scenario Outline: 表單 user 姓名欄位僅部分為字串時，只保留字串欄位不中斷登入
    Given 假提供者的 Apple 使用者為 sub "<sub>"、email "<email>"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 <user>
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "<email>" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "<expectedName>"，且沒有設定密碼

    Examples:
      | sub        | email                          | user                                      | expectedName |
      | a-1004-p1  | apple-partial-1@example.com    | {"name":{"firstName":123,"lastName":"王"}} | 王           |
      | a-1004-p2  | apple-partial-2@example.com    | {"name":{"firstName":"小明","lastName":123}} | 小明         |

  Scenario: id_token 已有 name 聲明時優先採用，不被表單 user 覆蓋
    Given 假提供者的 Apple 使用者為 sub "a-1010"、email "apple-claimname@example.com"、name "蘋果本名"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"表單名"}}
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "apple-claimname@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "蘋果本名"，且沒有設定密碼

  Scenario: 嚴禁信任未簽章表單 user.email：id_token 與 user.email 不一致時只採 id_token
    Given 假提供者的 Apple 使用者為 sub "a-1005"、email "signed-idtoken@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"誠實"},"email":"forged-victim@example.com"}
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "signed-idtoken@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "誠實"，且沒有設定密碼
    And 資料庫不應有 Email 為 "forged-victim@example.com" 的會員

  Scenario: 嚴禁信任未簽章表單 user.email：id_token 無 email 但 user.email 有值時仍走補填 Email 流程
    Given 假提供者的 Apple 使用者為 sub "a-1006"、省略 email、email_verified 省略、is_private_email 省略
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"補填君"},"email":"forged@example.com"}
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "email-required" 與 ticket，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "forged@example.com" 的會員

  Scenario: 回訪登入不傳 user 欄位時，不覆寫既有的顯示名稱
    Given 假提供者的 Apple 使用者為 sub "a-1007"、email "apple-returning@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    And 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"原名"}}
    And 時間經過 1 天
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "apple-returning@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "原名"，且沒有設定密碼
    And 該會員應有 2 筆登入方式為 "apple" 的成功登入紀錄

  Scenario: 重放已核銷的 Apple 完成票證被拒，導回登入頁且不建立 Session
    Given 假提供者的 Apple 使用者為 sub "a-1008"、email "apple-replay@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    And 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    When 瀏覽器重放剛才的 Apple 完成票證
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 個 Session

  Scenario: 過期的 Apple 完成票證（超過 2 分鐘）被拒
    Given 假提供者的 Apple 使用者為 sub "a-1009"、email "apple-expired@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 (無)
    Then 回應狀態碼應為 303
    And 導向的網址應為同站 Apple 完成端點，且不含 email 或 sub 等個資
    Given 時間經過 3 分鐘
    When 瀏覽器跟隨 303 完成同站 GET 回呼
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "apple-expired@example.com" 的會員

  Scenario Outline: 偽造、空白或缺少 ticket 參數呼叫 Apple 完成端點皆被拒且帶安全標頭
    When <請求>
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 回應不應發行 Session Cookie

    Examples:
      | 請求                                                         |
      | 瀏覽器以偽造的完成票證 "forged-opaque-ticket-value" 呼叫 Apple 完成端點 |
      | 瀏覽器以空票證呼叫 Apple 完成端點                            |
      | 瀏覽器不帶 ticket 參數呼叫 Apple 完成端點                    |

  Scenario: 多個並行請求同時核銷同一張 Apple 完成票證，僅有一個成功、其餘全部被拒
    Given 假提供者的 Apple 使用者為 sub "a-conc-1"、email "apple-conc@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"併發"}}
    Then 回應狀態碼應為 303
    And 導向的網址應為同站 Apple 完成端點，且不含 email 或 sub 等個資
    When 5 個瀏覽器同時以剛才的 Apple 完成票證呼叫完成端點
    Then 恰有 1 個請求導向 "https://member.1111.com.tw/profile" 並發行 Session Cookie，其餘全部導向 "https://member.1111.com.tw/login?social=error&code=failed" 且不發 Cookie
    And 資料庫中 Email 為 "apple-conc@example.com" 的會員應只有 1 位

  Scenario: 過期與已核銷的 Apple 完成票證納入背景清除作業，有效票證保留
    Given 資料庫中存在已過期、已核銷與尚有效的 Apple 完成票證
    When 執行過期資料清除作業清除 Apple 完成票證
    Then 已過期與已核銷的 Apple 完成票證應已清除，尚有效的票證應保留

  Scenario Outline: form_post 回呼取消或驗證失敗時，直接回 303 導回登入頁且不建會員
    Given 假提供者的 Apple 使用者為 sub "a-evil"、email "apple-attacker@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器以 Apple form_post 登入，但<狀況>
    Then 回應狀態碼應為 303
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 回應不應發行 Session Cookie
    And 資料庫不應有 Email 為 "apple-attacker@example.com" 的會員
    And 資料庫不應有提供者使用者代號為 "a-evil" 的社群身分
    And 資料庫不應建立任何 Apple 完成票證

    Examples:
      | 狀況                                                |
      | 使用者在提供者端取消授權                            |
      | 回呼的 state 被改成其他值                           |
      | 回呼沒有帶 state                                    |
      | 提供者簽發的 id_token，其 nonce 與發起時不同        |
      | 提供者簽發的 id_token，其簽章金鑰不在公布的 JWKS 中 |
      | 提供者簽發的 id_token，其 audience 不是本站 Client ID |
      | 回呼的瀏覽器沒有帶發起時的綁定 Cookie               |

  Scenario: 直接以 GET 呼叫 Apple 回呼端點被拒，導回登入頁且不發 Session
    When 瀏覽器直接以 GET 呼叫 Apple 回呼端點
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie

  Scenario: 惡意 returnUrl 發起 Apple 登入時回 400
    When 瀏覽器開始以 "apple" 社群登入，returnUrl 為 "https://evil.example.com/steal"
    Then 回應狀態碼應為 400
    And 回應不應導向任何網址

  Scenario: 直接以 GET 呼叫未啟用提供者的回呼端點被拒，導回登入頁且不發 Session
    When 瀏覽器直接以 GET 呼叫 "unknown" 回呼端點
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie

  Scenario: 直接以 POST 呼叫未啟用或非 Apple 提供者的回呼端點被拒，回 303 導回登入頁且帶安全標頭
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "apple"
    When 瀏覽器直接以 POST 呼叫 "unknown" 回呼端點
    Then 回應狀態碼應為 303
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 回應不應發行 Session Cookie
    When 瀏覽器直接以 POST 呼叫 "google" 回呼端點
    Then 回應狀態碼應為 303
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 回應不應發行 Session Cookie

  Scenario: Apple 完成端點發生 500 伺服器錯誤時仍保留安全標頭與 traceId，非完成端點 500 不加 Referrer-Policy
    Given 初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 "apple"
    And 假提供者的 Apple 使用者為 sub "a-500-1"、email "apple-500@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 (無)
    Then 回應狀態碼應為 303
    Given 之後執行 "UPDATE social_callback_tickets" 時資料庫回報錯誤碼 "42501"
    When 瀏覽器跟隨 303 完成同站 GET 回呼
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    And 回應應為包含 traceId 的 Problem Details
    When 解除模擬的資料庫錯誤
    Given 系統有一名狀態為 "Active" 的會員 "non-complete-500@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "non-complete-500@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 之後執行 "INSERT INTO email_otps" 時資料庫回報錯誤碼 "42501"
    When 會員 "non-complete-500@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 回應不應包含 Referrer-Policy "no-referrer" 標頭
