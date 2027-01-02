Feature: 社群登入：Apple Email 信任邊界、跨站綁定、2FA 與安全回歸
  身為會員與平台維運
  我希望 Apple Private Relay 與型別差異受到嚴格防護，且跨站 form_post 下綁定、2FA 與帳號限制完全一致
  以便不降低全站 Cookie 安全性也能正確完成所有會員流程

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "apple"

  Scenario: 跨提供者拿 Apple 完成票證呼叫 Google 完成端點被拒
    Given 假提供者的 Apple 使用者為 sub "a-cross-1"、email "apple-cross@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器向 Apple 發起登入並提交 form_post 回呼，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 (無)
    Then 回應狀態碼應為 303
    And 導向的網址應為同站 Apple 完成端點，且不含 email 或 sub 等個資
    When 瀏覽器以剛才的 Apple 完成票證呼叫 "google" 的完成端點
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=failed"
    And 回應不應發行 Session Cookie

  Scenario Outline: 真實已驗證 Email（字串或布林）碰撞本站已驗證會員時自動綁定並登入
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "<email>"，密碼為 "P@ssw0rd2026!"
    And 假提供者的 Apple 使用者為 sub "<sub>"、email "<email>"、email_verified 為 <ev>、is_private_email 為 <ip>
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 該會員應綁定 "apple" 社群身分，提供者使用者代號為 "<sub>"

    Examples:
      | sub      | email                     | ev         | ip         |
      | a-bind-1 | apple-bind-b@example.com  | 布林 true  | 布林 false |
      | a-bind-2 | apple-bind-s@example.com  | 字串 "true" | 字串 "false" |
      | a-bind-3 | apple-bind-o@example.com  | 字串 "true" | 省略       |

  Scenario Outline: Private Relay Email 無對應會員時建立已驗證無密碼會員
    Given 假提供者的 Apple 使用者為 sub "<sub>"、email "<email>"、email_verified 為 <ev>、is_private_email 為 <ip>
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"隱私"}}
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "<email>" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "隱私"，且沒有設定密碼

    Examples:
      | sub      | email                                  | ev          | ip         |
      | a-priv-1 | relay1@privaterelay.appleid.com        | 布林 true   | 布林 true  |
      | a-priv-2 | relay2@privaterelay.appleid.com        | 字串 "true" | 字串 "true" |

  Scenario Outline: Private Relay（或 is_private_email 異常、或 email_verified 非 true）碰撞既有會員時永不自動綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "<email>"，密碼為 "P@ssw0rd2026!"
    And 假提供者的 Apple 使用者為 sub "<sub>"、email "<email>"、email_verified 為 <ev>、is_private_email 為 <ip>
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=apple"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "<sub>" 的社群身分

    Examples:
      | sub       | email                                 | ev           | ip             |
      | a-nobind1 | relay-hit@privaterelay.appleid.com    | 布林 true    | 布林 false     |
      | a-nobind8 | relay-upper@PRIVATERELAY.APPLEID.COM  | 布林 true    | 布林 false     |
      | a-nobind2 | priv-bool@example.com                 | 布林 true    | 布林 true      |
      | a-nobind3 | priv-str@example.com                  | 字串 "true"  | 字串 "true"    |
      | a-nobind4 | priv-bad@example.com                  | 布林 true    | 字串 "invalid" |
      | a-nobind5 | unverified-b@example.com              | 布林 false   | 布林 false     |
      | a-nobind6 | unverified-s@example.com              | 字串 "false" | 布林 false     |
      | a-nobind9 | unverified-bad@example.com            | 字串 "invalid" | 布林 false   |
      | a-nobind7 | unverified-o@example.com              | 省略         | 布林 false     |

  Scenario Outline: email_verified 非 true 且無對應會員時，建立 Email 未驗證的無密碼會員
    Given 假提供者的 Apple 使用者為 sub "<sub>"、email "<email>"、email_verified 為 <ev>、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"未驗"}}
    Then 回應狀態碼應為 302
    And 資料庫應有 Email 為 "<email>" 的會員，狀態為 "Active"，Email 未驗證，顯示名稱為 "未驗"，且沒有設定密碼

    Examples:
      | sub     | email                      | ev           |
      | a-unv-1 | apple-unv-b@example.com    | 布林 false   |
      | a-unv-2 | apple-unv-s@example.com    | 字串 "false" |
      | a-unv-3 | apple-unv-o@example.com    | 省略         |

  Scenario: id_token 無可用 Email 時導向補填 Email 流程，並保留首次授權姓名
    Given 假提供者的 Apple 使用者為 sub "a-fill-1"、省略 email、email_verified 省略、is_private_email 省略
    And 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"保留姓名"}}
    When 使用者以補填票證送出 Email "apple-filled@example.com"
    Then 回應狀態碼應為 202
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "apple-filled@example.com"
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    And 資料庫應有 Email 為 "apple-filled@example.com" 的會員，狀態為 "Active"，Email 已驗證，顯示名稱為 "保留姓名"，且沒有設定密碼
    And 該會員應綁定 "apple" 社群身分，提供者使用者代號為 "a-fill-1"

  Scenario: 跨站 form_post 下（不帶 Session Cookie）完成 Apple 綁定與解除綁定
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "apple-link-mgmt@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的 Apple 使用者為 sub "a-link-1"、email "other-apple@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 以 Session "甲" 發起綁定 "apple"，returnUrl 為 "https://member.1111.com.tw/security"，跨站 form_post 回呼（不帶 Session Cookie）並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=linked&provider=apple"
    And Email 為 "apple-link-mgmt@example.com" 的會員應綁定 "apple" 社群身分，提供者使用者代號為 "a-link-1"
    When 以 Session "甲" 查詢已綁定的社群帳號
    Then 回應狀態碼應為 200
    And 已綁定清單應只有 "apple"，hasPassword 為 true
    When 以 Session "甲" 解除綁定 "apple"，目前密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 204
    When 以 Session "甲" 查詢已綁定的社群帳號
    Then 已綁定清單應為空，hasPassword 為 true
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=apple"
    And 回應不應發行 Session Cookie

  Scenario: 跨站 form_post 綁定取得票證後由其他會員核銷被拒（LinkMemberId 劫持防護）
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "apple-victim@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "apple-hijacker@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "乙"
    And 假提供者的 Apple 使用者為 sub "a-hijack-1"、email "hijack@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 以 Session "甲" 發起綁定 "apple"，returnUrl 為 "https://member.1111.com.tw/security"，跨站 form_post 取得完成票證後改以 Session "乙" 呼叫完成端點
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"
    And 資料庫不應有提供者使用者代號為 "a-hijack-1" 的社群身分

  Scenario: 綁定 Apple 帶惡意 returnUrl 回 400
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "apple-badret@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    When 以 Session "甲" 呼叫 Apple 綁定端點且 returnUrl 為 "https://evil.example.com/steal"
    Then 回應狀態碼應為 400
    And 回應不應導向任何網址

  Scenario: 綁定 Apple 在提供者端取消時，直接回 303 導回白名單 returnUrl（未帶則回首頁）並帶安全標頭
    Given 已存在一名 Email 已驗證 的 Active 會員，Email 為 "apple-link-cancel@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    When 以 Session "甲" 發起綁定 "apple"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端取消 form_post
    Then 回應狀態碼應為 303
    And 導向的網址應為 "https://member.1111.com.tw/security?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"
    When 以 Session "甲" 發起綁定 "apple"，returnUrl 為 "(無)"，並在提供者端取消 form_post
    Then 回應狀態碼應為 303
    And 導向的網址應為 "https://member.1111.com.tw/?social=error&code=failed"
    And 回應應包含安全標頭 Cache-Control "no-store" 與 Referrer-Policy "no-referrer"

  Scenario: 啟用 2FA 的會員以 Apple 登入仍須第二步；持有 SameSite=Lax 信任裝置 Cookie 時略過第二步
    Given 假提供者的 Apple 使用者為 sub "a-tfa-1"、email "apple-tfa@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    And 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    And 該會員已啟用 Authenticator 第二因子
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 登入頁網址應帶有 social 為 "two-factor" 與 challengeToken，且 returnUrl 為 "https://member.1111.com.tw/profile"
    And 回應不應發行 Session Cookie
    When 瀏覽器以 Authenticator 目前的驗證碼完成第二步，並勾選信任此裝置
    Then 回應狀態碼應為 200
    And 回應應發行 Session Cookie
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie

  Scenario: 未啟用（Pending）會員以同 Email 的 Apple 登入被拒，不自動綁定也不建新帳號
    Given 已存在一名 Email 未驗證 的 Pending 會員，Email 為 "apple-pending@example.com"，密碼為 "P@ssw0rd2026!"
    And 假提供者的 Apple 使用者為 sub "a-pend-1"、email "apple-pending@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=apple"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "a-pend-1" 的社群身分

  Scenario: 被停權的會員以 Apple 登入被拒，並留下失敗紀錄
    Given 假提供者的 Apple 使用者為 sub "a-susp-1"、email "apple-suspended@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    And 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    And 該會員已被停權
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=error&code=suspended"
    And 回應不應發行 Session Cookie
    And 該會員應有 1 筆失敗的登入紀錄，原因為 "member-suspended"，登入方式為 "apple"

  Scenario: LDAP 員工帳號不能以 Apple 自動綁定
    Given 已存在一名 Email 已驗證的員工帳號，Email 為 "apple-emp@1111.com.tw"
    And 假提供者的 Apple 使用者為 sub "a-emp-1"、email "APPLE-EMP@1111.com.tw"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/login?social=link-required&provider=apple"
    And 回應不應發行 Session Cookie
    And 資料庫不應有提供者使用者代號為 "a-emp-1" 的社群身分

  Scenario: LDAP 員工帳號不能發起綁定 Apple
    Given 已存在一名已登入的員工帳號 "apple-emp-link@1111.com.tw" 並記下 Session 為 "甲"
    When 以 Session "甲" 呼叫 GET /api/v1/member/social-identities/apple/link
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"

  Scenario: 同時啟用 Apple 與 Google 時，Google 登入換票不受 AppleClientSecretHandler 干擾
    Given 假提供者的使用者為 sub "g-coexist-apple"、email "google-with-apple@example.com"、email 已驗證、name "Google 會員"
    When 瀏覽器以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 假提供者不應驗證過 ES256 client_secret JWT
    And 該會員應綁定 "google" 社群身分，提供者使用者代號為 "g-coexist-apple"
