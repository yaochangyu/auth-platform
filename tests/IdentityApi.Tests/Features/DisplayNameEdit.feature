Feature: 編輯顯示名稱
  身為會員
  我希望能修改自己的顯示名稱
  以便名稱有誤或想換稱呼時不必重新註冊

  # 顯示名稱：去除前後空白後長度 1–50（以 .NET 字元數計）。註冊目前不去除空白，這是編輯端新增的規則。
  # 欄位省略（null）代表不修改；傳空字串或全空白則是驗證失敗。
  # 沿用 PATCH /api/v1/member/profile 與寫入權限：第一方 Cookie 或第一方 Client 具 profile 範疇的 Bearer 都可修改，第三方 Token 一律 403。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "name-edit@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "name-edit@example.com" 的顯示名稱為 "舊名字"
    And 會員 "name-edit@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 修改顯示名稱成功，回應與之後讀取的個人檔案都是新名稱
    When 會員 "name-edit@example.com" 將顯示名稱修改為 "王小明"
    Then 回應狀態碼應為 200
    And 回應的顯示名稱應為 "王小明"
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "王小明"

  Scenario: 前後空白會被去除
    When 會員 "name-edit@example.com" 將顯示名稱修改為 "  王小明  "
    Then 回應狀態碼應為 200
    And 回應的顯示名稱應為 "王小明"
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "王小明"

  Scenario: 名稱剛好 50 字可以修改
    When 會員 "name-edit@example.com" 將顯示名稱修改為 50 個字的名稱
    Then 回應狀態碼應為 200

  Scenario Outline: 不合法的顯示名稱被拒絕，原名稱不變
    When 會員 "name-edit@example.com" 將顯示名稱修改為 <名稱>
    Then 回應狀態碼應為 400
    And 回應內容應為符合 RFC 7807 的驗證錯誤 Problem Details
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

    Examples:
      | 名稱                  |
      | ""                    |
      | "   "                 |
      | 51 個字的名稱         |

  Scenario: 只修改其他欄位時顯示名稱不變
    When 會員 "name-edit@example.com" 只將職稱修改為 "工程師"
    Then 回應狀態碼應為 200
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

  Scenario: 顯示名稱不合法時，同一請求的其他欄位也不寫入
    When 會員 "name-edit@example.com" 同時將顯示名稱修改為 "" 並將職稱修改為 "不該寫入"
    Then 回應狀態碼應為 400
    And 會員 "name-edit@example.com" 的職稱應為空

  Scenario: 只有 openid 範疇的 Bearer Token 不能修改
    When 會員 "name-edit@example.com" 改以 Client "native-mobile-app"、含 "openid" 範疇的 Bearer Token 將顯示名稱修改為 "越權"
    Then 回應狀態碼應為 403
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

  Scenario: 非第一方的 Bearer Token 即使具 profile 範疇也不能修改顯示名稱
    When 會員 "name-edit@example.com" 改以 Client "demo-third-party-app"、含 "profile" 範疇的 Bearer Token 將顯示名稱修改為 "第三方改名"
    Then 回應狀態碼應為 403
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

  Scenario: 無法識別 Client 的 Bearer Token 不能修改顯示名稱
    When 會員 "name-edit@example.com" 改以含 "profile" 範疇的 Bearer Token 將顯示名稱修改為 "不明改名"
    Then 回應狀態碼應為 403
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

  Scenario: 帶有 profile 範疇但 client_id 查無對應 Client 的 Bearer Token 不能修改顯示名稱
    When 會員 "name-edit@example.com" 改以 Client "non-existent-client"、含 "profile" 範疇的 Bearer Token 將顯示名稱修改為 "幽靈改名"
    Then 回應狀態碼應為 403
    And 會員 "name-edit@example.com" 讀取個人檔案的顯示名稱應為 "舊名字"

  Scenario: 未登入時修改顯示名稱失敗
    When 匿名使用者將顯示名稱修改為 "路人"
    Then 回應狀態碼應為 401
