@first-admin-setup
Feature: 首次啟動建立第一位超級管理員
  身為部署平台的人
  我希望在沒有任何超級管理員時以啟動權杖建立第一位超級管理員
  以便不必手動修改資料庫

  # 每個情境使用獨立的空資料庫：「沒有任何超級管理員」是全資料庫狀態，不能與其他情境共用。
  # #123：建立與升級出來的都是 super_admin；判斷是否需要初始設定只看 super_admin。

  Scenario: 沒有超級管理員時需要初始設定，並在日誌印出啟動權杖
    Given 全新資料庫上啟動的測試伺服器
    When 查詢初始設定狀態
    Then 回應狀態碼應為 200
    And 初始設定狀態應為需要
    And 初始設定狀態回應只含 required
    And 應用程式日誌應包含啟動權杖

  Scenario: 只有一般會員時仍需要初始設定
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 查詢初始設定狀態
    Then 初始設定狀態應為需要

  Scenario: 已有超級管理員時啟動，不產生權杖且設定 API 關閉
    Given 全新資料庫中已有一位超級管理員
    And 在該資料庫上啟動測試伺服器
    When 查詢初始設定狀態
    Then 初始設定狀態應為不需要
    And 應用程式日誌不應包含啟動權杖
    When 以任意權杖建立第一位管理員 "late@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-closed"
    And 會員 "late@1111.com.tw" 不應存在

  # 只剩 admin（沒有 super_admin）時沒有人能指派超級管理員，故重新開放初始設定。
  Scenario: 只有 admin 時仍需要初始設定，並可把該 admin 升為超級管理員
    Given 全新資料庫上啟動的測試伺服器
    And 有管理員 "admin@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 查詢初始設定狀態
    Then 初始設定狀態應為需要
    When 以啟動權杖建立第一位管理員 "admin@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 會員 "admin@1111.com.tw" 的角色應為 "super_admin"
    And 稽核紀錄應有 1 筆建立第一位管理員 "admin@1111.com.tw" 的紀錄，方式為 "promoted"，且不含權杖與密碼

  Scenario: 缺少啟動權杖時拒絕
    Given 全新資料庫上啟動的測試伺服器
    When 以權杖 "" 建立第一位管理員 "intruder@1111.com.tw"
    Then 回應狀態碼應為 400
    And 會員 "intruder@1111.com.tw" 不應存在
    And 稽核紀錄應有 0 筆
    And 初始設定狀態查詢結果仍為需要

  Scenario: 啟動權杖錯誤時拒絕
    Given 全新資料庫上啟動的測試伺服器
    When 以權杖 "wrong-token" 建立第一位管理員 "intruder@1111.com.tw"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-token-invalid"
    And 會員 "intruder@1111.com.tw" 不應存在
    And 稽核紀錄應有 0 筆
    And 初始設定狀態查詢結果仍為需要

  Scenario Outline: 啟動權杖錯誤時不觸及既有會員
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以權杖 "wrong-token" 建立第一位管理員 "member@1111.com.tw"，密碼為 "<password>"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-token-invalid"
    And 會員 "member@1111.com.tw" 的角色應為 "member"
    And 會員 "member@1111.com.tw" 的登入失敗次數應為 0
    And 稽核紀錄應有 0 筆

    Examples:
      | password        |
      | P@ssw0rd2026!   |
      | Wrong@pass2026! |

  Scenario: 啟動後以 SQL 指定超級管理員，舊權杖立即不可用
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 以 SQL 將會員 "member@1111.com.tw" 指定為超級管理員
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-closed"
    And 會員 "root@1111.com.tw" 不應存在
    And 稽核紀錄應有 0 筆
    And 初始設定狀態查詢結果為不需要

  Scenario: 以新 Email 建立第一位管理員
    Given 全新資料庫上啟動的測試伺服器
    And 請求來源 IP 為 "198.51.100.23"
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 回應不應包含 Set-Cookie 標頭
    And 會員 "root@1111.com.tw" 應為 Active、Email 已驗證的超級管理員
    And 稽核紀錄的來源 IP 應為 "198.51.100.23"
    And 稽核紀錄應有 1 筆建立第一位管理員 "root@1111.com.tw" 的紀錄，方式為 "created"，且不含權杖與密碼
    And 以 Email "root@1111.com.tw" 密碼 "P@ssw0rd2026!" 可成功登入

  Scenario: 新建立的超級管理員啟用二階段驗證前不能執行管理操作
    Given 全新資料庫上啟動的測試伺服器
    And 已以啟動權杖建立第一位管理員 "root@1111.com.tw"
    When 超級管理員 "root@1111.com.tw" 持管理 Token 查詢管理員清單
    Then 回應狀態碼應為 403

  Scenario: 建立成功後權杖失效、設定關閉
    Given 全新資料庫上啟動的測試伺服器
    And 已以啟動權杖建立第一位管理員 "root@1111.com.tw"
    When 再次以同一啟動權杖建立第一位管理員 "second@1111.com.tw"
    Then 回應狀態碼應為 409
    And 會員 "second@1111.com.tw" 不應存在
    And 初始設定狀態查詢結果為不需要

  Scenario Outline: 新帳號資料不合法時拒絕，權杖仍可使用
    Given 全新資料庫上啟動的測試伺服器
    When 以啟動權杖建立第一位管理員，Email "<email>"、密碼 "<password>"、確認密碼 "<confirm>"、顯示名稱 "<name>"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/validation-failed"
    And 稽核紀錄應有 0 筆
    And 以啟動權杖建立第一位管理員 "root@1111.com.tw" 仍可成功

    Examples:
      | email         | password      | confirm       | name |
      | not-an-email  | P@ssw0rd2026! | P@ssw0rd2026! | 管理員 |
      | a@1111.com.tw | weak          | weak          | 管理員 |
      | a@1111.com.tw | P@ssw0rd2026! | Different1!   | 管理員 |
      | a@1111.com.tw | P@ssw0rd2026! | P@ssw0rd2026! |      |

  Scenario Outline: 既有會員以正確密碼升級，不覆蓋密碼與顯示名稱
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位狀態為 <state> 的會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 會員 "member@1111.com.tw" 應為 Active、Email 已驗證的超級管理員
    And 會員 "member@1111.com.tw" 的密碼雜湊與顯示名稱應未改變
    And 會員 "member@1111.com.tw" 的 Email 驗證時間應符合 <state> 升級規則
    And 稽核紀錄應有 1 筆建立第一位管理員 "member@1111.com.tw" 的紀錄，方式為 "promoted"，且不含權杖與密碼

    Examples:
      | state   |
      | Active  |
      | Pending |

  Scenario: 密碼不符註冊強度規則的既有會員仍可升級
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "weak"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "weak"
    Then 回應狀態碼應為 201

  Scenario: Email 大小寫不同視為同一會員
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "Member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 會員 "member@1111.com.tw" 應為 Active、Email 已驗證的超級管理員
    And Email 不分大小寫為 "member@1111.com.tw" 的會員應只有 1 位

  Scenario: Email 大小寫不同不可繞過停權
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位狀態為 Suspended 的會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "MEMBER@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-suspended"
    And Email 不分大小寫為 "member@1111.com.tw" 的會員應只有 1 位

  Scenario: 升級時密碼正確會歸零登入失敗次數
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "Wrong@pass2026!"
    Then 會員 "member@1111.com.tw" 的登入失敗次數應為 1
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 會員 "member@1111.com.tw" 的登入失敗次數應為 0

  Scenario: 升級既有會員時撤銷所有既有登入
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "member@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "Wrong@pass2026!"
    Then 回應狀態碼應為 400
    And 兩台裝置的登入仍有效
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 兩台裝置的登入皆已失效
    And 會員 "member@1111.com.tw" 的 SecurityStamp 應已刷新
    And 會員 "member@1111.com.tw" 的所有 Session 皆已撤銷
    And 以 Email "member@1111.com.tw" 密碼 "P@ssw0rd2026!" 可成功登入

  Scenario: 既有會員密碼錯誤時拒絕並累計失敗次數，第 4 次起退避
    Given 全新資料庫上啟動的測試伺服器，並放寬限流
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "Wrong@pass2026!"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-credentials-invalid"
    And 會員 "member@1111.com.tw" 的角色應為 "member"
    And 會員 "member@1111.com.tw" 的登入失敗次數應為 1
    When 再以錯誤密碼嘗試升級 "member@1111.com.tw" 3 次
    And 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "member@1111.com.tw" 的角色應為 "member"

  Scenario: 停權會員不可升級
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位狀態為 Suspended 的會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-suspended"
    And 會員 "member@1111.com.tw" 的角色應為 "member"
    And 稽核紀錄應有 0 筆

  Scenario: 停權會員密碼錯誤時不洩漏停權狀態
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位狀態為 Suspended 的會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "Wrong@pass2026!"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-credentials-invalid"
    And 稽核紀錄應有 0 筆

  Scenario: 沒有密碼的社群登入會員不可直接升級
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位沒有密碼的會員 "social@1111.com.tw"
    When 以啟動權杖建立第一位管理員 "social@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-credentials-invalid"
    And 會員 "social@1111.com.tw" 的角色應為 "member"
    And 會員 "social@1111.com.tw" 的登入失敗次數應為 0
    And 稽核紀錄應有 0 筆

  Scenario: 併發請求只產生一位管理員
    Given 全新資料庫上啟動的測試伺服器，並放寬限流
    When 同時以啟動權杖送出 5 個不同 Email 的建立請求
    Then 應只有 1 個回應為 201，其餘為 409
    And 超級管理員應只有 1 位
    And 稽核紀錄應有 1 筆

  Scenario: 併發送出同一新 Email 只成功一次
    Given 全新資料庫上啟動的測試伺服器，並放寬限流
    When 同時以啟動權杖送出 5 個相同 Email 的建立請求
    Then 應只有 1 個回應為 201，其餘為 409
    And 超級管理員應只有 1 位
    And 稽核紀錄應有 1 筆

  # #167：落敗請求已確認「需要初始設定」、尚未比對權杖時，另一請求完成建立並作廢權杖。以閘門固定交錯順序。
  # 用同一 Email 與錯誤密碼：設定關閉後不得再驗勝出者的密碼或累計失敗次數。
  Scenario Outline: 併發落敗的請求在設定完成後一律回報設定已關閉
    Given 全新資料庫上啟動的測試伺服器，可暫停超級管理員查詢
    When 以<token>、密碼 "Wrong@pass2026!" 建立第一位管理員 "root@1111.com.tw" 的請求停在確認需要初始設定之後，期間另一請求以同一 Email 完成建立
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-closed"
    And 會員 "root@1111.com.tw" 的登入失敗次數應為 0
    And 超級管理員應只有 1 位
    And 稽核紀錄應有 1 筆建立第一位管理員 "root@1111.com.tw" 的紀錄，方式為 "created"，且不含權杖與密碼

    Examples:
      | token    |
      | 啟動權杖 |
      | 錯誤權杖 |

  Scenario: 稽核資料表尚未建立時不建立任何資料
    Given 全新資料庫上啟動的測試伺服器，但沒有稽核資料表
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/setup-not-ready"
    And 會員 "root@1111.com.tw" 不應存在
    When 建立稽核資料表
    And 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201

  Scenario: 超級管理員全部被移除後，重啟才重新開放
    Given 全新資料庫上啟動的測試伺服器
    And 已以啟動權杖建立第一位管理員 "root@1111.com.tw"
    And 資料庫中所有超級管理員被改回一般會員
    When 查詢初始設定狀態
    Then 初始設定狀態應為不需要
    When 再次以同一啟動權杖建立第一位管理員 "second@1111.com.tw"
    Then 回應狀態碼應為 409
    When 重新啟動測試伺服器
    And 查詢初始設定狀態
    Then 初始設定狀態應為需要
    When 以重啟前的啟動權杖建立第一位管理員 "second@1111.com.tw"
    Then 回應狀態碼應為 403
    When 以啟動權杖建立第一位管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201

  Scenario: 超過嘗試次數時限流
    Given 全新資料庫上啟動的測試伺服器
    When 連續以錯誤權杖送出 6 次建立請求
    Then 前 5 次回應應為 403
    And 回應狀態碼應為 429
    And 回應應包含 Retry-After 標頭

  Scenario: 示範環境設定值不再自動建立管理員
    Given 全新資料庫上以舊的 Auth:SeedAdminEmail 與 Auth:SeedAdminPassword 設定啟動的測試伺服器
    Then 會員 "admin@demo.local" 不應存在
    And 超級管理員應只有 0 位
    When 查詢初始設定狀態
    Then 初始設定狀態應為需要

  Scenario: 密碼登入停用的既有會員不能以啟動權杖升級
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And "member@1111.com.tw" 帳號累計已連續失敗 99 次
    When 再以錯誤密碼嘗試升級 "member@1111.com.tw" 1 次
    Then 回應狀態碼應為 403
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

  # #121：特殊符號只認 ASCII 標點（同 PasswordSpecialCharacters.feature）。
  Scenario Outline: 新帳號密碼只有 ASCII 標點以外的符號時拒絕
    Given 全新資料庫上啟動的測試伺服器
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "<password>"
    Then 回應狀態碼應為 400
    And 欄位 "password" 的錯誤訊息應包含 "半形標點"
    And 會員 "root@1111.com.tw" 不應存在
    And 稽核紀錄應有 0 筆
    And 以啟動權杖建立第一位管理員 "root@1111.com.tw" 仍可成功

    Examples:
      | password   |
      | Abcdef12 x |
      | Abcdef12中 |
      | Abcdef12！ |

  Scenario: 新帳號密碼使用 ASCII 標點可建立並登入
    Given 全新資料庫上啟動的測試伺服器
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "Abcdef12~x"
    Then 回應狀態碼應為 201
    And 以 Email "root@1111.com.tw" 密碼 "Abcdef12~x" 可成功登入

  # ---- #216：收斂稽核寫入前的保護 ----

  Scenario: 稽核寫不進去時不建立第一位管理員
    Given 全新資料庫上啟動的測試伺服器
    And 稽核資料表拒絕新增
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 500
    And 會員 "root@1111.com.tw" 不應存在
    And 稽核紀錄應有 0 筆
    When 查詢初始設定狀態
    Then 初始設定狀態應為需要

  Scenario: 稽核寫不進去時既有會員的升級與登入撤銷全部回復
    Given 全新資料庫上啟動的測試伺服器
    And 初始設定資料庫有一位一般會員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "member@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    And 稽核資料表拒絕新增
    When 以啟動權杖建立第一位管理員 "member@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 500
    And 會員 "member@1111.com.tw" 的角色應為 "member"
    And 兩台裝置的登入仍有效
    And 稽核紀錄應有 0 筆

  Scenario: 建立第一位管理員的稽核逐欄內容
    Given 全新資料庫上啟動的測試伺服器
    And 請求來源 IP 為 "::ffff:198.51.100.23"
    When 以啟動權杖建立第一位管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    Then 回應狀態碼應為 201
    And 稽核紀錄 "admin.bootstrap" 逐欄應為
      | 欄位            | 值                                              |
      | occurred_at     | 現在                                            |
      | actor_member_id | {會員:root@1111.com.tw}                         |
      | client_ip       | ::ffff:198.51.100.23                            |
      | target_type     | member                                          |
      | target_id       | {會員:root@1111.com.tw}                         |
      | before_json     | (無)                                            |
      | after_json      | (無)                                            |
      | details_json    | {"email":"root@1111.com.tw","method":"created"} |
