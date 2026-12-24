@first-admin-setup
Feature: 密碼事件寫入管理稽核紀錄
  身為平台管理員
  我希望能查到某會員的登入失敗與密碼異動
  以便調查帳號遭盜用

  # 規格：docs/specs/password-policy.md、ADR-0016（#113）。audit_logs 不可改刪，每個情境使用獨立資料庫。
  # 「稽核紀錄」皆指 target_type=member、actor 與 target 為該會員。actor 只代表被嘗試的帳號，操作者可能是他人。

  Background:
    Given 全新資料庫上啟動的測試伺服器
    And 稽核情境的會員 "audit@example.com"

  Scenario: 密碼錯誤
    When 稽核會員從 IP "203.0.113.50" 以錯誤密碼登入
    Then 回應狀態碼應為 401
    And 稽核會員應有 1 筆登入失敗稽核，原因 "invalid-password"、方式 "password"、IP "203.0.113.50"

  Scenario Outline: 帳號狀態擋下的登入
    Given 稽核會員的狀態為 "<狀態>"
    When 稽核會員以正確密碼登入
    Then 稽核會員最新的登入失敗稽核原因應為 "<原因>"

    Examples:
      | 狀態       | 原因              |
      | 待驗證     | member-not-active |
      | 停權       | member-suspended  |
      | 密碼已到期 | password-expired  |

  Scenario: 退避中與密碼登入停用後的請求不寫稽核
    Given 稽核會員的狀態為 "密碼登入停用"
    When 稽核會員以正確密碼登入
    Then 回應狀態碼應為 403
    And 稽核紀錄總筆數應為 0

  Scenario: 退避中被擋下的請求不寫稽核
    Given 稽核會員連續 4 次以錯誤密碼登入
    When 稽核會員以正確密碼登入
    Then 回應狀態碼應為 429
    And 稽核紀錄總筆數應為 4

  Scenario: 登入第二步失敗
    Given 稽核會員已啟用 Authenticator
    When 稽核會員通過密碼後提交錯誤的第二因子
    Then 稽核會員最新的登入失敗稽核原因應為 "invalid-second-factor"
    And 稽核會員最新稽核的方式應為 "two-factor"

  Scenario Outline: 敏感操作的密碼與第二因子失敗
    Given 稽核會員已啟用 Authenticator 並已登入
    When 稽核會員執行 "<操作>" 並提交錯誤的<憑據>
    Then 稽核會員最新的登入失敗稽核原因應為 "<原因>"
    And 稽核會員最新稽核的方式應為 "reentry"

    Examples:
      | 操作           | 憑據     | 原因                  |
      | 改密碼         | 目前密碼 | invalid-password      |
      | 變更 Email     | 目前密碼 | invalid-password      |
      | 關閉二階段驗證 | 第二因子 | invalid-second-factor |

  Scenario: 不存在的帳號與成功登入都不寫稽核
    When 以不存在的帳號登入
    And 稽核會員以正確密碼登入
    Then 回應狀態碼應為 200
    And 稽核紀錄總筆數應為 0

  Scenario Outline: 密碼異動
    When 稽核會員完成 "<異動>"
    Then 回應狀態碼應為 <狀態碼>
    And 稽核會員應有 1 筆 "<事件>" 稽核

    Examples:
      | 異動         | 狀態碼 | 事件                   |
      | 改密碼       | 200    | member.password_change |
      | 重設密碼     | 200    | member.password_reset  |
      | 首次設定密碼 | 204    | member.password_set    |
      | 到期強制變更 | 200    | member.password_change |

  Scenario: 到期強制變更標示觸發原因
    When 稽核會員完成 "到期強制變更"
    Then 稽核會員 "member.password_change" 稽核的 trigger 應為 "expired"

  Scenario: 稽核內容不含任何秘密
    Given 稽核會員依序經歷登入失敗、到期強制變更、改密碼、重設密碼、首次設定密碼
    Then 稽核紀錄不應包含任何用過的密碼、密碼雜湊、權杖、驗證碼或 Email

  Scenario Outline: 稽核無法寫入時密碼異動整筆回復
    Given 稽核會員已準備好 "<異動>" 並授權過第三方應用程式
    And <稽核狀況>
    When 稽核會員送出該異動
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 稽核會員的密碼、安全戳記、密碼歷史與第三方 Token 應未改變
    And 該異動使用的憑據應仍未使用

    Examples:
      | 異動         | 稽核狀況           |
      | 改密碼       | 稽核資料表已不存在 |
      | 改密碼       | 稽核資料表拒絕新增 |
      | 重設密碼     | 稽核資料表拒絕新增 |
      | 首次設定密碼 | 稽核資料表拒絕新增 |
      | 到期強制變更 | 稽核資料表拒絕新增 |

  Scenario: 稽核表不存在時登入失敗回應不變
    Given 稽核資料表已不存在
    When 稽核會員從 IP "203.0.113.50" 以錯誤密碼登入
    Then 回應狀態碼應為 401
