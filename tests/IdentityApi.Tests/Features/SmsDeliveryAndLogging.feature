@sms-delivery-logging
Feature: 簡訊傳送失敗處理、日誌個資遮罩與開發環境限制
  身為平台維運與資安人員
  我希望簡訊傳送失敗時不洩漏內部例外原文、日誌不含手機號碼與驗證碼，且僅在非正式環境允許 Logging 發送器
  以符合資安與審查標準

  Scenario: 三竹簡訊傳送失敗時，回應不含例外原文與敏感資訊，狀態碼與對外訊息符合規格，且日誌不含手機號碼與回應本文
    Given 測試伺服器設定為使用三竹簡訊，且閘道回應狀態為 "statuscode=k\nError=InternalSecret_0912345678"
    When 請求以三竹簡訊發送驗證碼至手機 "0912345678"
    Then 簡訊端點回應狀態碼應為 500
    And 簡訊端點錯誤回應類型應為 "https://auth.1111.com.tw/errors/sms-send-failed" 且標題應為 "簡訊發送失敗"
    And 簡訊端點錯誤回應應包含有效的 traceId
    And 簡訊端點錯誤回應不應包含 "InternalSecret" 或 "statuscode=k" 或 "0912345678"
    And 簡訊相關日誌不應包含手機號碼 "0912345678"
    And 簡訊相關日誌不應包含回應本文 "InternalSecret"

  Scenario: 三竹簡訊傳送成功時，日誌不含收件人手機號碼與驗證碼，仍可從狀態碼追查
    Given 測試伺服器設定為使用三竹簡訊，且閘道回應成功
    When 請求以三竹簡訊發送驗證碼至手機 "0923456789"
    Then 簡訊端點回應狀態碼應為 200
    And 簡訊相關日誌應記錄成功發送狀態碼 "1"
    And 簡訊相關日誌不應包含手機號碼 "0923456789"
    And 簡訊相關日誌不應包含本次發送的簡訊驗證碼

  Scenario Outline: 三竹簡訊 HTTP 錯誤或逾時時，回應不含例外原文與手機號碼且日誌不含手機號碼
    Given 測試伺服器設定為使用三竹簡訊，且閘道發生 "<故障類型>"
    When 請求以三竹簡訊發送驗證碼至手機 "<手機號碼>"
    Then 簡訊端點回應狀態碼應為 500
    And 簡訊端點錯誤回應類型應為 "https://auth.1111.com.tw/errors/sms-send-failed" 且標題應為 "簡訊發送失敗"
    And 簡訊端點錯誤回應應包含有效的 traceId
    And 簡訊端點錯誤回應不應包含 "MitakeSecret" 或 "Timed out" 或 "<手機號碼>"
    And 簡訊相關日誌不應包含手機號碼 "<手機號碼>"
    And 簡訊相關日誌不應包含回應本文 "MitakeSecret"

    Examples:
      | 故障類型 | 手機號碼   |
      | HTTP 500 | 0912345671 |
      | 逾時     | 0912345672 |

  Scenario: 簡訊傳送發生未預期例外時，不會被當成傳送失敗，且回應不含例外原文並記錄錯誤日誌
    Given 測試伺服器注入會拋出未預期例外 "SecretInternalDatabaseDetail" 的簡訊發送器
    When 請求以三竹簡訊發送驗證碼至手機 "0934567890"
    Then 簡訊端點回應狀態碼應為 500
    And 簡訊端點錯誤回應類型不應為 "https://auth.1111.com.tw/errors/sms-send-failed"
    And 簡訊端點錯誤回應應包含有效的 traceId
    And 簡訊端點錯誤回應不應包含 "SecretInternalDatabaseDetail"
    And 測試伺服器應記錄包含 "SecretInternalDatabaseDetail" 的 Error 等級日誌

  Scenario Outline: 非開發環境不可啟用 LoggingEmailSender 與 LoggingSmsSender，改為回退並記錄警告
    Given 測試伺服器以 "<環境>" 環境啟動並設定 Email 與 Sms Provider 為 Logging
    Then 解析出的 IEmailSender 應為 SmtpEmailSender
    And 解析出的 ISmsSender 應為 MitakeSmsSender
    And 測試伺服器應記錄 Warning 等級的回退日誌

    Examples:
      | 環境       |
      | Production |
      | Staging    |
