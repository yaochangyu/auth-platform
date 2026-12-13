Feature: 授權端點依伺服器端 Session 判斷登入狀態
  身為已登出某台裝置的會員
  我希望被撤銷或過期的瀏覽器登入狀態不能再取得 OAuth 授權碼
  以便單機登出或「登出所有裝置」對 SSO 授權流程同樣立即生效

  # Session 由 member-api 擁有，auth-server 只讀。
  # 測試只建立 sessions 表的必要欄位（id、member_id、created_at、last_seen_at、revoked_at），欄位名稱比照 member-api。
  # 有效條件：未撤銷、最後活動未滿 14 天、建立未滿 30 天（與 member-api 的 SessionPolicy 一致，邊界情境是兩邊漂移的防線）。
  # 時間一律相對測試時鐘計算；每個「拒絕」情境的 Cookie 與 Security Stamp 本身都是正確的，唯一的差異是 Session 狀態。
  # auth-server 只讀 Session、不更新最後活動時間，因此只用 SSO、不進會員中心的使用者，Session 閒置 14 天後仍會過期。

  Background:
    Given 初始化 Auth Server 測試伺服器

  Scenario: Session 仍有效的 Cookie 可取得 Authorization Code
    Given 會員已登入且持有有效的主網域 Session Cookie
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向網址應帶有 Authorization Code 與原始 state

  Scenario: Session 已被撤銷的 Cookie 不能取得 Authorization Code
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 已被撤銷
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"
    And 重定向網址不應帶有 Authorization Code

  Scenario: Session 已被撤銷且帶 prompt=none 時回報 login_required
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 已被撤銷
    When 以 Client "member-web-spa" 及合法的 PKCE 參數並帶 prompt=none 發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為該 Client 已登記的 redirect_uri
    And 重定向網址的 error 參數應為 "login_required"

  Scenario: 最後活動超過 14 天的 Session 不能取得 Authorization Code
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 最後活動時間為 14 天又 1 分鐘前
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"

  Scenario: 建立已滿 30 天的 Session 即使近期仍有活動也不能取得 Authorization Code
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 建立於 30 天又 1 分鐘前，且最後活動時間為 1 分鐘前
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"

  Scenario: 不含 Session 識別碼的舊格式 Cookie 視為未登入
    Given 會員持有不含 Session 識別碼、其餘（含目前 Security Stamp）皆有效的舊格式 Session Cookie
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"

  Scenario: Cookie 內的 Session 屬於其他會員時視為未登入
    Given 會員持有他人 Session 識別碼的 Session Cookie
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"

  Scenario: Cookie 內的 Session 識別碼在資料庫查無資料時視為未登入
    Given 會員持有查無對應 Session 的 Session Cookie
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向目標應為會員登入頁 "https://member.1111.com.tw/login"

  Scenario: 同一會員撤銷一台裝置的 Session，不影響另一台裝置
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員另有一台裝置持有另一組有效的 Session Cookie
    And 該會員第一台裝置的 Session 已被撤銷
    And 會員改用另一台裝置的 Session Cookie
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向網址應帶有 Authorization Code 與原始 state

  Scenario Outline: 接近期限但尚未過期的 Session 仍可取得 Authorization Code
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 建立於 <建立時間>前，且最後活動時間為 <最後活動>前
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 回應狀態碼應為 302
    And 重定向網址應帶有 Authorization Code 與原始 state

    Examples:
      | 建立時間           | 最後活動           |
      | 13 天 23 小時 59 分鐘 | 13 天 23 小時 59 分鐘 |
      | 29 天 23 小時 59 分鐘 | 1 分鐘             |

  Scenario: 導向同意頁後 Session 被撤銷，提交同意被拒絕且不建立授權紀錄
    Given 會員已登入且已被導向第三方 Client 的同意頁
    And 該會員的 Session 已被撤銷
    When 會員勾選範疇 "openid、profile、email" 並按下同意
    Then 回應狀態碼應為 401
    And 授權紀錄不應包含範疇 "openid"

  Scenario: 授權請求只讀取 Session，不更新最後活動時間
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的 Session 最後活動時間為 10 分鐘前
    When 以 Client "member-web-spa" 及合法的 PKCE 參數發起授權請求
    Then 重定向網址應帶有 Authorization Code 與原始 state
    And 該會員 Session 的最後活動時間應維持不變
