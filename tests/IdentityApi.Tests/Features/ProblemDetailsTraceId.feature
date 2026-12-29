@problem-details-trace-id
Feature: 自行建立的錯誤回應皆須包含 traceId
  身為維運與除錯人員
  我希望所有由 Filter 與 Controller 自行建立的 ProblemDetails 錯誤回應都帶上 traceId
  以便從用戶端回報的錯誤追蹤到對應的請求日誌

  Background:
    Given 初始化測試伺服器

  Scenario: 密碼到期與無密碼阻擋 Filter 回應皆包含 traceId
    Given 系統已存在密碼已到期的會員 "expired-trace@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 該會員嘗試在密碼到期狀態下登入並取得 changeToken
    Then 回應狀態碼應為 403
    And 最新錯誤回應應包含有效的 traceId
    When 該會員在密碼到期變更端點漏填目前密碼
    Then 回應狀態碼應為 400
    And 最新錯誤回應應包含有效的 traceId

  Scenario: 無密碼會員於需目前密碼端點被 LoginGuardFilter 擋下時包含 traceId
    Given 系統已存在沒有密碼的社群會員 "nopass-trace@1111.com.tw" 並已登入
    When 該會員呼叫變更手機端點但帳號尚未設定密碼
    Then 回應狀態碼應為 400
    And 最新錯誤回應應包含有效的 traceId

  Scenario: 超級管理員未啟用二階段驗證被 TwoFactorRequiredFilter 擋下時包含 traceId
    Given 系統已存在尚未啟用二階段驗證的超級管理員 "superadmin-trace@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並已登入
    When 該超級管理員呼叫受二階段驗證保護的個人資料端點
    Then 回應狀態碼應為 403
    And 最新錯誤回應應包含有效的 traceId

  Scenario: 密碼已到期的已登入會員呼叫 BlockWhenPasswordExpired 端點時包含 traceId
    Given 系統已存在密碼已到期的會員 "expired-guard-trace@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並已建立密碼登入 Session
    When 該密碼到期會員呼叫受密碼到期保護的變更手機端點
    Then 回應狀態碼應為 403
    And 最新錯誤回應應包含有效的 traceId
