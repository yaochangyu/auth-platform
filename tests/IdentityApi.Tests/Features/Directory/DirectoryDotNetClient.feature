@directory
Feature: .NET on Linux 連線 OpenLDAP
  身為開發者
  我希望確認 System.DirectoryServices.Protocols 在 Linux 上的實際行為
  以便後續單依事實決定登入、改密碼與錯誤處理的作法

  # 規格：docs/specs/openldap-integration.md §4、§4.1、§8；§14 必驗 7（#120）。
  # 受測的是 .NET 客戶端（libldap），對象是自建映像的 OpenLDAP。

  Background:
    Given 以自建映像啟動 OpenLDAP
    And 目錄中有一個密碼為 P1 的員工

  Scenario: 信任自建 CA 時 LDAPS 連線成功
    When 以信任自建 CA 的客戶端經 LDAPS bind
    Then bind 應成功

  Scenario Outline: 憑證驗證不通過時拒絕連線
    When 客戶端在 <情況> 下經 LDAPS bind
    Then 連線應失敗
    And 失敗原因應可與密碼錯誤分辨

    Examples:
      | 情況                       |
      | 不信任簽發伺服器憑證的 CA  |
      | 連線主機名與憑證不符       |

  Scenario: 明文連線不能用來 bind
    When 客戶端不經 TLS 以正確密碼 bind
    Then 應無法連線或回 confidentialityRequired，不可是 invalidCredentials

  Scenario: Password Modify extended operation 以本人身分改密碼
    When 客戶端以該員工身分 bind 後送出 Password Modify，新密碼含 ASCII 標點與中文字
    Then 操作應成功
    And 以新密碼 bind 應成功
    And 以密碼 P1 bind 應失敗

  Scenario: 改密碼時目前密碼錯誤
    When 客戶端送出的 Password Modify 目前密碼不正確
    Then 客戶端取得的 result code 應為 unwillingToPerform
    And 以密碼 P1 bind 應成功

  Scenario Outline: 能由回傳結果分辨失敗原因
    When 發生 <情況>
    Then 客戶端取得的 result code 應為 <result code>
    And 錯誤訊息應能辨識為 <原因>

    Examples:
      | 情況               | result code         | 原因     |
      | 密碼錯誤的 bind    | invalidCredentials  | 憑證錯誤 |
      | 改成強度不足的密碼 | constraintViolation | 強度不足 |
      | 改成用過的密碼     | constraintViolation | 沿用舊密碼 |
      | 改成目前的密碼     | constraintViolation | 沿用舊密碼 |

  @isolated
  Scenario: 伺服器無回應時在設定的逾時內失敗
    Given LDAP 逾時設定為 3 秒
    And openldap 停止回應但連接埠仍可連上
    When 客戶端嘗試 bind
    Then 操作應在 5 秒內以目錄無法使用失敗

  # bind 之後的操作：LdapConnection.Timeout 不可靠（dotnet/runtime#136587，實測超過 30 秒），LDAPNETWORK_TIMEOUT 無效，期限須由應用程式控制。
  @isolated
  Scenario: 連線後伺服器停止回應時由呼叫端期限失敗
    Given LDAP 逾時設定為 3 秒
    And 客戶端已 bind 成功
    When openldap 停止回應後客戶端以自訂期限送出查詢
    Then 操作應在 5 秒內以目錄無法使用失敗

  @isolated
  Scenario: 伺服器連不上時可與密碼錯誤分辨
    Given openldap 已停止
    When 客戶端嘗試 bind
    Then 失敗原因應為目錄無法使用

  Scenario: 併發 bind 結果互不干擾
    Given 目錄中有 20 個密碼各不相同的員工
    When 同時以各自的正確密碼與錯誤密碼各 bind 一次
    Then 所有正確密碼的 bind 應成功
    And 所有錯誤密碼的 bind 應失敗

  Scenario: 不靠密碼政策回應控制項也能得知密碼狀態
    Given 服務帳號已將該員工重設為臨時密碼
    When 該員工以臨時密碼 bind 成功
    Then 服務帳號讀取屬性即可得知 pwdReset 為 TRUE 與 pwdChangedTime

  Scenario Outline: 改密碼被拒時能由密碼政策回應控制項得知原因
    When 客戶端附上密碼政策要求控制項，將密碼改成 <新密碼>
    Then 回應控制項的錯誤碼應為 <錯誤碼>

    Examples:
      | 新密碼     | 錯誤碼                          |
      | 強度不足者 | insufficientPasswordQuality (5) |
      | 目前的密碼 | passwordInHistory (8)           |
      | 用過的密碼 | passwordInHistory (8)           |

  Scenario: 到期帳號 bind 只能得知憑證錯誤
    Given 該員工的密碼已超過有效期限
    When 該員工以密碼 P1 bind
    Then 客戶端取得的 result code 應為 invalidCredentials
