Feature: 公開端點業務層限速 (Rate Limiting) 與防爆破防護
  身為系統安全架構師
  我希望針對公開開放的認證相關端點配置滑動視窗限速
  以防範惡意暴力破解、撞庫與郵件轟炸攻擊

  Background:
    Given 初始化測試伺服器

  Scenario: 連續多次呼叫註冊端點超出頻率限制時回傳 429 與 Retry-After
    Given 來自客戶端 IP "203.0.113.10"
    When 該客戶端快速連續呼叫註冊 API 5 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 該客戶端再次呼叫註冊 API
    Then 回應狀態碼應為 429
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/too-many-requests"
    And 回應標頭應包含 "Retry-After"

  Scenario: 連續多次呼叫忘記密碼端點超出頻率限制時回傳 429 與 Retry-After
    Given 來自客戶端 IP "203.0.113.11"
    When 該客戶端快速連續呼叫忘記密碼 API 5 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 該客戶端再次呼叫忘記密碼 API
    Then 回應狀態碼應為 429
    And 回應內容應為符合 RFC 7807 的 Problem Details 錯誤
    And 回應標頭應包含 "Retry-After"

  Scenario: 不同客戶端 IP 擁有獨立的限速配額
    Given 來自客戶端 IP "203.0.113.20"
    When 該客戶端快速連續呼叫註冊 API 5 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 另一來自客戶端 IP "203.0.113.21" 呼叫註冊 API
    Then 回應狀態碼應為非 429

  # 限流以「解析後的客戶端 IP」為準：只有受信任反向代理（Auth:TrustedProxies）轉送的 X-Forwarded-For 才會採用，
  # 且只取代理附加的最右一筆；其餘一律以實際連線來源為準，呼叫端無法靠偽造標頭繞過或嫁禍他人。
  # 其餘情境的「來自客戶端 IP」隱含連線來自受信任反向代理（203.0.113.9），由它轉送該 IP。
  # 登入限額為 15 次、公開端點為 5 次（同一視窗內）。

  Scenario Outline: 連線來源不受信任時，偽造 X-Forwarded-For 不能繞過限流
    Given 連線來源不是受信任的反向代理
    When 該客戶端每次以不同的 X-Forwarded-For 快速連續呼叫<API> API <次數> 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 該客戶端再以另一個 X-Forwarded-For 呼叫<API> API
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/too-many-requests"

    Examples:
      | API  | 次數 |
      | 註冊 | 5    |
      | 登入 | 15   |

  Scenario Outline: 受信任反向代理轉送時，在 X-Forwarded-For 前面偽造位址不能繞過限流
    Given 來自客戶端 IP "203.0.113.50"
    When 該客戶端每次在 X-Forwarded-For 前面加上不同的偽造位址快速連續呼叫<API> API <次數> 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 該客戶端再於 X-Forwarded-For 前面加上另一個偽造位址呼叫<API> API
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/too-many-requests"

    Examples:
      | API  | 次數 |
      | 註冊 | 5    |
      | 登入 | 15   |

  Scenario: 不受信任來源偽造他人 IP 耗盡配額，不影響該 IP 經受信任反向代理的請求
    Given 連線來源不是受信任的反向代理
    When 該客戶端固定以 X-Forwarded-For "203.0.113.77" 快速連續呼叫註冊 API 5 次
    And 連線來源改為受信任的反向代理並轉送客戶端 IP "203.0.113.77" 呼叫註冊 API
    Then 回應狀態碼應為非 429

  Scenario: 同一客戶端存取不同公開端點擁有獨立的限速配額
    Given 來自客戶端 IP "203.0.113.30"
    When 該客戶端快速連續呼叫註冊 API 5 次
    Then 所有前置請求皆應獲得非 429 的回應
    When 該客戶端呼叫忘記密碼 API
    Then 回應狀態碼應為非 429
