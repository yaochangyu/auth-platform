@directory
Feature: 目錄密碼政策
  身為資安管理者
  我希望 LDAP 帳號的密碼政策由目錄強制，且與資料庫帳號一致
  以免員工帳號成為政策上的缺口

  # 規格：docs/specs/openldap-integration.md §7；§14 必驗 2～6（#120）。
  # P1～P5 為互不相同且符合強度規則的密碼。特殊符號＝ASCII 標點 U+0021–002F、003A–0040、005B–0060、007B–007E。

  Background:
    Given 以自建映像啟動 OpenLDAP
    And 目錄中有一個密碼為 P1 的員工

  Scenario: 預設政策的設定值
    Then 預設密碼政策應為:
      | 屬性                | 值       |
      | pwdCheckQuality     | 2        |
      | pwdUseCheckModule   | TRUE     |
      | pwdMinLength        | 8        |
      | pwdMaxLength        | 512      |
      | pwdInHistory        | 3        |
      | pwdMustChange       | TRUE     |
      | pwdAllowUserChange  | TRUE     |
      | pwdSafeModify       | FALSE    |
      | pwdLockout          | FALSE    |
      | pwdGraceAuthnLimit  | 0        |
      | pwdMinAge           | 0        |
      | pwdMaxAge           | 15552000 |
      | pwdExpireWarning    | 1209600  |

  # ── pwdReset（必驗 2）──

  Scenario: 臨時密碼只能用來改密碼
    Given 服務帳號已將該員工重設為臨時密碼
    When 該員工以臨時密碼 bind
    Then bind 應成功
    And 在改密碼前，查詢自己的條目應以 insufficientAccessRights 被拒
    When 該員工在同一連線以 Password Modify 將密碼改為 P2
    Then 操作應成功
    And 該員工的 pwdReset 應已清除
    And 查詢自己的條目不應再以 insufficientAccessRights 被拒
    And 以密碼 P2 bind 應成功

  # ── 到期（必驗 3）──

  Scenario: 密碼超過有效期限且沒有寬限登入時 bind 失敗
    Given 該員工的密碼已超過有效期限
    When 該員工以密碼 P1 bind
    Then bind 應失敗

  Scenario: 到期條目經服務帳號寫入新密碼後恢復可用
    Given 該員工的密碼已超過有效期限
    When 服務帳號只寫入該員工的 userPassword 為 P2
    Then 以密碼 P2 bind 應成功
    And 該員工的 pwdReset 不應為 TRUE
    And 該員工的 pwdChangedTime 應更新

  # ── 強度（必驗 4）──

  Scenario Outline: 缺任一類字元即拒絕
    When 該員工將密碼改為缺少 <類別> 的 12 字密碼
    Then 操作應以密碼強度不足被拒

    Examples:
      | 類別     |
      | 大寫字母 |
      | 小寫字母 |
      | 數字     |
      | 特殊符號 |

  Scenario: 32 個 ASCII 標點每一個都算特殊符號
    Then 32 個 ASCII 標點逐一作為密碼中唯一的特殊符號時，改密碼都應成功

  Scenario Outline: ASCII 標點以外的字元不算特殊符號
    When 該員工將密碼改為只以 <字元> 充當特殊符號的密碼
    Then 操作應以密碼強度不足被拒

    Examples:
      | 字元             |
      | 半形空白         |
      | 全形驚嘆號 U+FF01 |
      | 中文句號 U+3002  |
      | 中文字           |

  Scenario Outline: 長度界限
    When 該員工將密碼改為符合四類字元的 <密碼>
    Then 結果應為 <結果>

    Examples:
      | 密碼                              | 結果 |
      | 7 個 ASCII 字元                   | 拒絕 |
      | 8 個 ASCII 字元                   | 接受 |
      | 128 個字、其中 124 個為中文字     | 接受 |
      | UTF-8 長度恰為 512 byte           | 接受 |
      | UTF-8 長度為 513 byte             | 拒絕 |

  Scenario: 含多位元組字元的密碼改完能以同一字串 bind
    When 該員工將密碼改為含中文與 ASCII 標點的密碼
    Then 以同一字串 bind 應成功

  # ── 歷史（必驗 5）──

  Scenario Outline: 目前與前 3 次密碼被擋
    Given 該員工依序將密碼改為 P2、P3、P4、P5
    When 該員工將密碼改為 <舊密碼>
    Then 操作應以政策違反被拒

    Examples:
      | 舊密碼 |
      | P5     |
      | P4     |
      | P3     |
      | P2     |

  Scenario: 第 4 次以前的密碼可再使用
    Given 該員工依序將密碼改為 P2、P3、P4、P5
    When 該員工將密碼改為 P1
    Then 操作應成功

  # ── 停用（必驗 6）──

  Scenario: pwdEndTime 在未啟用 pwdLockout 時仍擋下 bind
    Given 服務帳號已將該員工的 pwdEndTime 設為過去時間
    Then 以密碼 P1 bind 應失敗
    When 服務帳號清除該員工的 pwdEndTime
    Then 以密碼 P1 bind 應成功

  Scenario: 連續密碼錯誤不由目錄鎖定
    When 該員工以錯誤密碼 bind 100 次
    Then 以密碼 P1 bind 應成功
