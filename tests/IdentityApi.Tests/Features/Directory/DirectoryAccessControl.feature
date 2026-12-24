Feature: 目錄存取控制
  身為平台維運者
  我希望 identity-api 的服務帳號只有必要的權限
  以免服務帳號外洩時密碼雜湊被讀走，或政策檢查被繞過

  # 規格：docs/specs/openldap-integration.md §2.2、§7.1；§14 必驗 1、8（#120）。
  # 一律以自建映像的 OpenLDAP 驗證，不使用 rootdn 執行受測操作。

  Background:
    Given 以自建映像啟動 OpenLDAP
    And 目錄中有員工 A 與員工 B

  Scenario Outline: 服務帳號讀不到密碼屬性
    Given 員工 A 改過一次密碼
    When 服務帳號查詢員工 A 的 <屬性>
    Then 查詢結果不應包含該屬性的值

    Examples:
      | 屬性         |
      | userPassword |
      | pwdHistory   |

  Scenario: 服務帳號能完成日常管理操作
    When 服務帳號新增一個帶臨時密碼與 pwdReset 的員工條目
    Then 操作應成功
    And 服務帳號應能讀到該條目的 entryUUID、pwdReset 與 pwdChangedTime
    And 服務帳號應能修改該條目的 mail、pwdReset、pwdEndTime 與 userPassword

  Scenario Outline: 服務帳號重設密碼時品質與歷史仍生效
    Given 員工 A 依序用過密碼 P1、P2
    When 服務帳號以 <方式> 將員工 A 的密碼設為 <密碼>
    Then 操作應以政策違反被拒
    And 員工 A 以密碼 P2 bind 應成功

    Examples:
      | 方式                      | 密碼       |
      | 重設（同時寫入 pwdReset） | 不符強度者 |
      | 重設（同時寫入 pwdReset） | P1         |
      | 到期自助重設              | 不符強度者 |
      | 到期自助重設              | P1         |

  Scenario: 服務帳號重設後密碼以雜湊保存且需變更
    When 服務帳號將員工 A 重設為一組符合政策的臨時密碼
    Then 員工 A 的 pwdReset 應為 TRUE
    And 以維運身分讀取的 userPassword 不應是明文

  Scenario: 到期自助重設不帶 pwdReset
    When 服務帳號只寫入員工 A 的 userPassword
    Then 員工 A 的 pwdReset 不應為 TRUE

  Scenario: 員工只能改自己的密碼，讀不到任何人的密碼
    Then 員工 A 應能以本人身分改自己的密碼
    And 員工 A 改員工 B 的密碼應被拒
    And 員工 A 讀取自己或員工 B 的 userPassword 與 pwdHistory 應取不到值
    And 員工 A 修改自己的 pwdReset 或 pwdEndTime 應被拒

  Scenario Outline: 服務帳號不能超出 people 範圍
    When 服務帳號嘗試 <操作>
    Then 操作應被拒

    Examples:
      | 操作                       |
      | 修改密碼政策條目           |
      | 在 ou=services 新增條目    |
      | 讀取 cn=config             |
      | 修改自己的密碼政策指派屬性 |

  Scenario Outline: 匿名與空密碼 bind 被拒
    When 以 <身分> 進行 simple bind
    Then bind 應失敗

    Examples:
      | 身分                   |
      | 無 DN、無密碼          |
      | 員工 A 的 DN、空密碼   |
      | 服務帳號的 DN、空密碼  |
