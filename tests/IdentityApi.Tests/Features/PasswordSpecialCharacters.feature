Feature: 密碼特殊符號只認 ASCII 標點
  身為平台
  我希望所有入口以同一組 ASCII 標點認定密碼的特殊符號
  以便各系統（含之後的 LDAP 密碼政策）對「強密碼」的判斷一致

  # 規格：docs/specs/openldap-integration.md §7（#121）。
  # 特殊符號＝32 個可見 ASCII 標點：U+0021–002F、003A–0040、005B–0060、007B–007E。
  # 空白、中文、全形、表情符號等仍可出現在密碼裡，只是不算特殊符號。只影響之後設定的密碼。
  # 入口：註冊、變更密碼、重設密碼、到期強制變更、社群會員設定密碼；初始設定見 FirstAdminSetup.feature。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "microsoft"

  Scenario Outline: 各入口都不把 ASCII 標點以外的字元當特殊符號
    Given 一個可於「<入口>」送出新密碼的使用者
    When 於「<入口>」送出新密碼 "<密碼>"
    Then 回應狀態碼應為 400
    And 欄位 "<欄位>" 的錯誤訊息應包含 "半形標點"
    And 「<入口>」不應有任何密碼被建立或變更
    When 於「<入口>」改送新密碼 "Abcdef12!x"
    Then 「<入口>」應成功
    And 可用新密碼 "Abcdef12!x" 通過密碼驗證

    # 密碼內唯一的「非英數」字元依序為：半形空白、中文、全形驚嘆號
    Examples:
      | 入口         | 欄位        | 密碼       |
      | 註冊         | password    | Abcdef12 x |
      | 註冊         | password    | Abcdef12中 |
      | 註冊         | password    | Abcdef12！ |
      | 變更密碼     | newPassword | Abcdef12 x |
      | 變更密碼     | newPassword | Abcdef12中 |
      | 變更密碼     | newPassword | Abcdef12！ |
      | 重設密碼     | newPassword | Abcdef12 x |
      | 重設密碼     | newPassword | Abcdef12中 |
      | 重設密碼     | newPassword | Abcdef12！ |
      | 到期強制變更 | newPassword | Abcdef12 x |
      | 到期強制變更 | newPassword | Abcdef12中 |
      | 到期強制變更 | newPassword | Abcdef12！ |
      | 設定密碼     | newPassword | Abcdef12 x |
      | 設定密碼     | newPassword | Abcdef12中 |
      | 設定密碼     | newPassword | Abcdef12！ |

  Scenario Outline: 其他非 ASCII 標點字元同樣不算特殊符號
    When 使用者以下列資料呼叫註冊 API
      | email                   | password | confirmPassword | displayName |
      | special-other@1111.test | <密碼>   | <密碼>          | 王大明      |
    Then 回應狀態碼應為 400
    And 欄位 "password" 的錯誤訊息應包含 "半形標點"

    # 依序為：全形空白、中文句號、重音字母、英鎊符號、表情符號
    Examples:
      | 密碼       |
      | Abcdef12　x |
      | Abcdef12。 |
      | Abcdef12é  |
      | Abcdef12£  |
      | Abcdef12😀 |

  Scenario: 32 個 ASCII 標點每一個都可單獨作為特殊符號
    When 逐一以 "Abcdef12" 加上下列每一個字元作為密碼註冊不同帳號
      """
      !"#$%&'()*+,-./:;<=>?@[\]^_`{|}~
      """
    Then 共 32 次註冊應全部回應 201

  Scenario Outline: 各入口都接受 ASCII 標點
    Given 一個可於「<入口>」送出新密碼的使用者
    When 於「<入口>」送出新密碼 "<密碼>"
    Then 「<入口>」應成功
    And 可用新密碼 "<密碼>" 通過密碼驗證

    # 前四列取四段範圍的頭尾字元
    Examples:
      | 入口         | 密碼       |
      | 註冊         | Abcdef12!/ |
      | 變更密碼     | Abcdef12:@ |
      | 重設密碼     | Abcdef12[` |
      | 到期強制變更 | Abcdef12{~ |
      | 設定密碼     | Abcdef12_. |

  Scenario: 密碼可同時包含 ASCII 標點與其他字元
    Given 一個可於「註冊」送出新密碼的使用者
    When 於「註冊」送出新密碼 "Abc12!中 文！"
    Then 「註冊」應成功
    And 可用新密碼 "Abc12!中 文！" 通過密碼驗證

  Scenario Outline: 既有密碼不受新規則影響，仍可登入
    Given 一名既有會員 "legacy-login-<代號>@1111.test"，密碼為 "<密碼>"
    When 使用者以 Email "legacy-login-<代號>@1111.test" 密碼 "<密碼>" 呼叫登入 API
    Then 回應狀態碼應為 200

    Examples:
      | 代號      | 密碼       |
      | space     | Abcdef12 x |
      | cjk       | Abcdef12中 |
      | fullwidth | Abcdef12！ |

  Scenario: 既有密碼仍可作為目前密碼，改成符合新規則的密碼
    Given 一名既有會員 "legacy-change@1111.test"，密碼為 "Abcdef12中"
    And 該既有會員已以密碼 "Abcdef12中" 登入
    When 該既有會員將密碼由 "Abcdef12中" 改為 "Abcdef12!x"
    Then 回應狀態碼應為 200

  Scenario: 到期的既有密碼仍被認得，依新規則改密碼後登入
    Given 一名既有會員 "legacy-expired@1111.test"，密碼為 "Abcdef12中"
    And 該既有會員的密碼已於 181 天前設定
    When 使用者以 Email "legacy-expired@1111.test" 密碼 "Abcdef12中" 呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 回應應帶有 changeToken
    When 該既有會員以變更票證設定新密碼 "Abcdef12!x"
    Then 回應狀態碼應為 200
    And 可用新密碼 "Abcdef12!x" 通過密碼驗證
