Feature: 密碼事件寫入管理稽核紀錄
  身為平台管理員
  我希望能查到某會員的登入失敗與密碼異動
  以便調查帳號遭盜用

  # 規格：docs/specs/password-policy.md、ADR-0016（#113）。audit_logs 不可改刪，斷言一律以該會員的 target_id 限定。
  # 「稽核紀錄」皆指 target_type=member、actor 與 target 為該會員、client_ip 為請求來源 IP。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "audit@example.com"，密碼為 "P@ssw0rd2026!"

  Scenario: 密碼錯誤
    When 從 IP "203.0.113.50" 以密碼 "Wrong-P@ssw0rd!" 登入 "audit@example.com"
    Then 該會員應有 1 筆稽核紀錄 "member.login_failed"，原因 "invalid-password"、方式 "password"、IP "203.0.113.50"

  Scenario Outline: 帳號狀態擋下的登入
    Given <前置>
    When 以 Email "audit@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 該會員最新的稽核紀錄 "member.login_failed" 原因應為 "<原因>"

    Examples:
      | 前置                       | 原因              |
      | 該會員狀態為 Pending       | member-not-active |
      | 該會員狀態為 Suspended     | member-suspended  |
      | 該會員的密碼登入已停用     | password-disabled |
      | 該會員的密碼已於 181 天前設定 | password-expired  |

  Scenario: 登入第二步失敗
    Given 該會員已啟用 Authenticator
    When 該會員通過密碼後提交錯誤的第二因子
    Then 該會員應有 1 筆稽核紀錄 "member.login_failed"，原因 "invalid-second-factor"、方式 "two-factor"

  Scenario Outline: 重新輸入密碼與敏感操作的第二因子失敗
    Given 該會員已啟用 Authenticator 並持有 Session Cookie
    When 該會員執行 "<操作>" 並提交錯誤的<憑據>
    Then 該會員應有 1 筆稽核紀錄 "member.login_failed"，原因 "<原因>"、方式 "reentry"

    Examples:
      | 操作           | 憑據     | 原因                  |
      | 改密碼         | 目前密碼 | invalid-password      |
      | 關閉二階段驗證 | 第二因子 | invalid-second-factor |

  Scenario: 退避中被擋下的請求不寫稽核
    Given "audit@example.com" 已連續失敗 4 次
    When 以 Email "audit@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 該會員的 "member.login_failed" 稽核紀錄應有 4 筆

  Scenario: 不存在的帳號不寫稽核
    When 以 Email "audit-nobody@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
    And 稽核紀錄總筆數應未增加

  Scenario: 成功登入不寫稽核
    When 以 Email "audit@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200
    And 稽核紀錄總筆數應未增加

  Scenario Outline: 密碼異動
    Given <前置>
    When <操作>
    Then 該會員應有 1 筆稽核紀錄 "<事件>"

    Examples:
      | 前置                               | 操作                     | 事件                   |
      | 該會員已登入                       | 該會員變更密碼           | member.password_change |
      | 該會員取得重設密碼權杖             | 以該權杖重設密碼為新密碼 | member.password_reset  |
      | 該會員沒有密碼且已以社群登入       | 該會員以 Email 驗證碼設定密碼 | member.password_set |

  Scenario: 到期強制變更標示觸發原因
    Given 該會員的密碼已於 181 天前設定
    And 該會員以正確密碼登入並取得變更票證
    When 以變更票證設定新密碼
    Then 該會員最新的稽核紀錄 "member.password_change" 的 trigger 應為 "expired"

  Scenario: 稽核內容不含任何秘密
    Given 該會員依序經歷登入失敗、改密碼、重設密碼
    Then 該會員的稽核紀錄不應包含任何用過的密碼、密碼雜湊、重設權杖或 Email

  Scenario Outline: 稽核表不存在時密碼異動不生效
    Given <前置>
    And 稽核資料表已不存在
    When <操作>
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 該會員的密碼與 Security Stamp 應未改變
    And <憑據仍有效>

    Examples:
      | 前置                         | 操作                          | 憑據仍有效       |
      | 該會員已登入                 | 該會員變更密碼                | 該 Session 仍有效 |
      | 該會員取得重設密碼權杖       | 以該權杖重設密碼為新密碼      | 該權杖仍未使用   |
      | 該會員沒有密碼且已以社群登入 | 該會員以 Email 驗證碼設定密碼 | 該驗證碼仍未使用 |

  Scenario: 稽核表不存在時登入失敗回應不變
    Given 稽核資料表已不存在
    When 以 Email "audit@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
