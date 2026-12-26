@administrator-management
Feature: 超級管理員的升級與降級
  身為超級管理員
  我希望只有超級管理員能指派、撤銷管理員與升降超級管理員
  以便管理權限的異動收斂在最少的人手上，且平台不會失去最後一位超級管理員

  # #123；規格 openldap-integration.md §6、ADR-0017。
  # 角色路徑：member ⇄ admin ⇄ super_admin，不可跳級。存取控制（誰不能呼叫）見 AdministratorManagement.feature。
  # 「超級管理員 X」＝ role=super_admin、Active、已啟用二階段驗證。

  Background:
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有管理員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  Scenario: 超級管理員把 admin 升為超級管理員
    Given 會員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 升級 "amy@1111.com.tw"
    Then 回應狀態碼應為 201
    And 會員 "amy@1111.com.tw" 的角色應為 "super_admin"
    And 會員 "amy@1111.com.tw" 的 SecurityStamp 應已刷新
    And 兩台裝置的登入皆已失效
    And 稽核紀錄應有 1 筆 "super_admin.grant"，操作者 "root@1111.com.tw"、對象 "amy@1111.com.tw"、角色由 "admin" 變為 "super_admin"
    And 應寄給 "amy@1111.com.tw" 一封主旨為 "您已被指派為超級管理員" 的通知信，內文含操作者 "root@1111.com.tw" 與時間
    And 通知信內文不含任何密碼

  Scenario: 超級管理員把另一位超級管理員降為 admin
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "second@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 與第二因子在兩台裝置登入
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 降級 "second@1111.com.tw"
    Then 回應狀態碼應為 204
    And 會員 "second@1111.com.tw" 的角色應為 "admin"
    And 會員 "second@1111.com.tw" 的 SecurityStamp 應已刷新
    And 兩台裝置的登入皆已失效
    And 稽核紀錄應有 1 筆 "super_admin.revoke"，操作者 "root@1111.com.tw"、對象 "second@1111.com.tw"、角色由 "super_admin" 變為 "admin"
    And 應寄給 "second@1111.com.tw" 一封主旨為 "您的超級管理員權限已撤銷" 的通知信，內文含操作者 "root@1111.com.tw" 與時間

  Scenario: 可降級停權中的超級管理員
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "second@1111.com.tw" 的狀態改為 "Suspended"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 降級 "second@1111.com.tw"
    Then 回應狀態碼應為 204
    And 啟用中的超級管理員應只有 1 位

  Scenario Outline: 不允許的角色異動
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "bob@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 <狀態碼>
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/<錯誤>"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

    Examples:
      | 動作 | 對象               | 狀態碼 | 錯誤                                  | 角色        |
      | 降級 | root@1111.com.tw   | 409    | cannot-demote-self                    | super_admin |
      | 撤銷 | root@1111.com.tw   | 409    | cannot-revoke-self                    | super_admin |
      | 撤銷 | second@1111.com.tw | 409    | super-administrator-must-be-demoted   | super_admin |
      | 指派 | second@1111.com.tw | 409    | already-administrator                 | super_admin |
      | 升級 | second@1111.com.tw | 409    | already-super-administrator           | super_admin |
      | 升級 | bob@1111.com.tw    | 409    | not-administrator                     | member      |
      | 降級 | amy@1111.com.tw    | 409    | not-super-administrator               | admin       |
      | 降級 | bob@1111.com.tw    | 409    | not-super-administrator               | member      |

  Scenario Outline: 只能升級啟用中的 admin
    Given 會員 "amy@1111.com.tw" 的狀態改為 "<狀態>"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 升級 "amy@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And 會員 "amy@1111.com.tw" 的角色應為 "admin"
    And 稽核紀錄應有 0 筆

    Examples:
      | 狀態      |
      | Pending   |
      | Suspended |

  Scenario Outline: 密碼錯誤時不做任何變更
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "Wrong@pass2026!" <動作> "<對象>"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 會員 "root@1111.com.tw" 的登入失敗次數應為 1
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

    Examples:
      | 動作 | 對象               | 角色        |
      | 升級 | amy@1111.com.tw    | admin       |
      | 降級 | second@1111.com.tw | super_admin |

  # 由測試的另一條連線先持有 administrator-roles 的 advisory lock，確認請求已在等待後才放開。
  Scenario: 等鎖期間操作者被降級，升級不生效
    Given 測試持有管理員角色鎖
    When 超級管理員 "root@1111.com.tw" 送出升級 "amy@1111.com.tw"
    And 1 個請求在等鎖時把 "root@1111.com.tw" 改為 admin 後放開
    Then 回應狀態碼應為 403
    And 會員 "amy@1111.com.tw" 的角色應為 "admin"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

  Scenario Outline: 稽核寫入失敗時整個操作回滾
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 稽核資料表拒絕新增
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 不應寄出任何管理員通知信

    Examples:
      | 動作 | 對象               | 角色        |
      | 升級 | amy@1111.com.tw    | admin       |
      | 降級 | second@1111.com.tw | super_admin |
