Feature: 個人檔案寫入端點限第一方，第三方 Token 一律回 403
  身為平台安全架構師
  我希望 PATCH /api/v1/member/profile 僅允許第一方瀏覽器 Session Cookie 與第一方 Client 的 Token 寫入
  以便落實 ADR 0008 §2「第三方 Token 不得存取寫入端點」，防止第三方應用竄改會員資料

  Background:
    Given 初始化 Auth Server 測試伺服器
    And 會員已登入且持有有效的主網域 Session Cookie

  Scenario: 第一方瀏覽器 Session Cookie 呼叫更新個人檔案成功
    When 以會員 Session Cookie 呼叫 PATCH 個人檔案 API 修改顯示名稱為 "瀏覽器新名字" 與職稱 "架構師"
    Then 回應狀態碼應為 200
    And 以 Session Cookie 讀取個人檔案的顯示名稱應為 "瀏覽器新名字" 且職稱應為 "架構師"

  Scenario Outline: 第一方 Client 的 Token 具 profile 範疇呼叫更新個人檔案成功
    Given 已以 Client "<Client>" 取得僅含範疇 "openid、profile" 的 Access Token
    When 攜帶該 Access Token 呼叫 PATCH 個人檔案 API 修改顯示名稱為 "第一方改名" 與職稱 "工程師"
    Then 回應狀態碼應為 200
    And 以 Session Cookie 讀取個人檔案的顯示名稱應為 "第一方改名" 且職稱應為 "工程師"

    Examples:
      | Client            |
      | native-mobile-app |
      | member-web-spa    |

  Scenario: 第三方 Client 的 Token 即使具 profile 範疇呼叫更新個人檔案也應回 403，且資料不變
    Given 會員已完成第三方 Client "demo-third-party-app" 授權並取得含範疇 "openid profile" 的 Access Token
    When 攜帶該 Access Token 呼叫 PATCH 個人檔案 API 修改顯示名稱為 "第三方竄改" 與職稱 "駭客"
    Then 回應狀態碼應為 403
    And 以 Session Cookie 讀取個人檔案的顯示名稱應為 "測試會員" 且職稱應為空

  Scenario: 第三方 Client 的 Token 僅具 openid 範疇呼叫更新個人檔案應回 403，且資料不變
    Given 會員已完成第三方 Client "demo-third-party-app" 授權並取得含範疇 "openid" 的 Access Token
    When 攜帶該 Access Token 呼叫 PATCH 個人檔案 API 修改顯示名稱為 "第三方無權限" 與職稱 "駭客"
    Then 回應狀態碼應為 403
    And 以 Session Cookie 讀取個人檔案的顯示名稱應為 "測試會員" 且職稱應為空

  Scenario: 第三方 Client 的 Token 具 profile 範疇仍可呼叫 GET 個人檔案讀取
    Given 會員已完成第三方 Client "demo-third-party-app" 授權並取得含範疇 "openid profile" 的 Access Token
    When 攜帶該 Access Token 呼叫 GET 個人檔案 API
    Then 回應狀態碼應為 200
