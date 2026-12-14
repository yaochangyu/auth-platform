Feature: OAuth 授權流程的二階段驗證
  身為已啟用二階段驗證的會員
  我希望從第三方應用程式走 OAuth 授權登入時，同樣要通過第二因子
  以便授權流程不會成為繞過 2FA 的後門

  # 架構事實（ADR 0012）：auth-server 沒有自己的登入端點，會員未登入時只會 302 到 member-web 的登入頁（帶 returnUrl＝原授權網址），
  # 唯一能發出 Session Cookie 的路徑是 identity-api 的登入（已被 2FA 擋住），所以 OAuth 不需要另一套第二步，只要確保：
  #   1. 授權網址作為 returnUrl 在兩步之間原樣保留（含查詢字串），第二步通過後前端才回到授權流程；
  #   2. 非 .1111.com.tw 的回跳網址在第一步就被拒絕，攻擊者不能借 2FA 流程導向別處；
  #   3. 信任裝置在授權流程同樣有效（回跳網址一樣回傳）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "oauth-tfa@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "oauth-tfa@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "oauth-tfa@example.com" 的第二因子設定為 "只有 Authenticator"

  Scenario: 以授權網址當回跳目標：第一步只發票證，第二步通過才登入並原樣回傳授權網址
    Given 會員 "oauth-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b" 登入第一步
    Then 回應狀態碼應為 202
    And 回應不應發放 Session Cookie
    When 會員 "oauth-tfa@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie
    And 回應的回跳目標應為 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b"

  Scenario: 第二步失敗時不回傳回跳目標、不發 Session，授權流程無法繼續
    Given 會員 "oauth-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b" 登入第一步
    When 會員 "oauth-tfa@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應不應發放 Session Cookie

  Scenario: 信任裝置在授權流程同樣有效
    Given 會員 "oauth-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b" 登入第一步
    And 會員 "oauth-tfa@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "oauth-tfa@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b" 登入第一步
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie
    And 回應的回跳目標應為 "https://auth.1111.com.tw/connect/authorize?client_id=demo-app&redirect_uri=https%3A%2F%2Fapp.example.com%2Fcb&response_type=code&scope=openid%20profile&state=a%26b"

  Scenario Outline: 不是 1111.com.tw 的回跳網址在第一步就被拒絕，不發票證
    When 會員 "oauth-tfa@example.com" 以密碼 "P@ssw0rd2026!" 並帶回跳目標 "<網址>" 登入第一步
    Then 回應狀態碼應為 400
    And 回應不應發放 Session Cookie

    Examples:
      | 網址                                             |
      | https://evil.example.com/connect/authorize?a=1   |
      | https://auth.1111.com.tw.evil.example.com/cb     |
      | //evil.example.com/connect/authorize             |
      | javascript:alert(1)                              |
