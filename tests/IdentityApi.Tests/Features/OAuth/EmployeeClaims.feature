@ldap @oauth
Feature: OIDC 員工帳號 Claims（account_type 與 email_verified）
  身為串接統一授權平台的第三方應用程式
  我希望在 ID Token、UserInfo 與 Discovery 中繼資料中收到 account_type 與正確的 email_verified
  以便區分一般會員與內部員工帳號

  # 規格：docs/specs/openldap-integration.md §5.9；issue #125。

  Background:
    Given 初始化 Auth Server 測試伺服器與自建 OpenLDAP

  Scenario: Discovery 中繼資料的 claims_supported 包含 account_type 與 email_verified
    When 使用者呼叫 GET /.well-known/openid-configuration 端點
    Then 回應狀態碼應為 200
    And 回應內容的 claims_supported 應包含 "account_type" 與 "email_verified"

  Scenario Outline: 授權 openid 範疇時，ID Token 與 UserInfo 皆包含正確的 account_type
    Given 已存在一名 <帳號類型描述> 帳號，已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 取得含範疇 "openid" 的 ID Token 與 Access Token
    Then ID Token 的 account_type claim 應為 "<期望值>"
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 回應的 account_type 應為 "<期望值>"

    Examples:
      | 帳號類型描述     | 期望值   |
      | 一般資料庫會員   | general  |
      | LDAP 內部員工    | employee |
      | LDAP 來源的管理員 | employee |

  Scenario Outline: 員工 Email 驗證前後，UserInfo 與 ID Token 的 email_verified 反映實際狀態
    Given 已存在一名 <驗證狀態> 的 LDAP 員工帳號，已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 取得含範疇 "openid、email" 的 ID Token 與 Access Token
    Then ID Token 的 email_verified claim 應為 <期望布林>
    When 以 Bearer Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 回應的 account_type 應為 "employee"
    And 回應的 email_verified 應為 <期望布林>

    Examples:
      | 驗證狀態     | 期望布林 |
      | Email 未驗證 | false    |
      | Email 已驗證 | true     |
