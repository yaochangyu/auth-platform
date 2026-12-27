@field-consent
Feature: 第三方會員資料欄位授權同意、UserInfo/Profile 統一過濾與個別收回
  身為會員與授權伺服器
  我希望在授權第三方應用程式時能逐欄檢視使用目的並控制選填欄位
  且 UserInfo 與 Member Profile API 遵循同一套授權過濾規則

  Background:
    Given 初始化 Auth Server 測試伺服器

  Scenario: 同意資訊逐欄列出欄位設定、使用目的與尚未填寫狀態
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員未填寫生日且手機號碼尚未驗證，但已填寫暱稱與學歷
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field        | required | purpose        |
      | nickname     | true     | 顯示您的帳號名稱   |
      | birthday     | false    | 提供生日祝福優惠   |
      | phone_number | false    | 簡訊通知職缺進度   |
      | education    | false    | 媒合適當職缺     |
    When 會員對第三方應用 "field-consent-app" 發起授權並取得同意資訊
    Then 回應狀態碼應為 200
    And 同意資訊的欄位清單應符合：
      | field        | label | required | purpose        | isFilled |
      | nickname     | 暱稱   | true     | 顯示您的帳號名稱   | true     |
      | birthday     | 生日   | false    | 提供生日祝福優惠   | false    |
      | phone_number | 手機號碼 | false    | 簡訊通知職缺進度   | false    |
      | education    | 學歷   | false    | 媒合適當職缺     | true     |

  Scenario: 會員僅勾選部分選填欄位時，UserInfo 與 Profile 僅回傳已同意欄位、實際值與不洩漏內部欄位
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員已填寫暱稱 "王大明"、學歷 "碩士"、通訊地址 "台北市信義區信義路五段7號" 與職稱 "工程師"
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose      |
      | nickname  | true     | 顯示帳號名稱   |
      | education | false    | 媒合學歷條件   |
      | address   | false    | 寄送實體贈品   |
      | job_title | false    | 媒合職稱條件   |
      | email     | false    | 寄送通知信     |
    When 會員對第三方應用 "field-consent-app" 發起授權並僅勾選欄位 "nickname、education、address" 同意
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname、education、address" 且不包含 "job_title、email、email_verified"
    And 資料回應的欄位 "nickname" 應為 "王大明"
    And 資料回應的欄位 "education" 應為 "碩士"
    And 資料回應的欄位 "address" 應為 "台北市信義區信義路五段7號"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、nickname、education、address" 且不包含 "job_title、email、email_verified、status、authSource、createdAt、updatedAt"
    And 資料回應的欄位 "nickname" 應為 "王大明"
    And 資料回應的欄位 "education" 應為 "碩士"
    And 資料回應的欄位 "address" 應為 "台北市信義區信義路五段7號"

  Scenario: 必要欄位不可於表單提交時被省略或取消
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員已填寫暱稱 "王大明"、學歷 "碩士"、通訊地址 "台北市信義區信義路五段7號" 與職稱 "工程師"
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose    |
      | education | true     | 必要學歷資格 |
      | email     | false    | 寄送通知信   |
    When 會員對第三方應用 "field-consent-app" 發起授權並嘗試只勾選欄位 "email" 提交同意
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、education、email、email_verified"
    And 資料回應的欄位 "education" 應為 "碩士"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、education、email"
    And 資料回應的欄位 "education" 應為 "碩士"
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field     | label | required | purpose    |
      | education | 學歷   | true     | 必要學歷資格 |
      | email     | Email | false    | 寄送通知信   |

  Scenario: 表單竄改注入未核准欄位時，授權後不得取得未核准欄位
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員已填寫暱稱 "王大明"、學歷 "碩士"、通訊地址 "台北市信義區信義路五段7號" 與職稱 "工程師"
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示名稱   |
    When 會員對第三方應用 "field-consent-app" 發起授權並嘗試只勾選欄位 "nickname、education" 提交同意
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname" 且不包含 "education"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、nickname" 且不包含 "education"

  Scenario: 已授權但未填寫的欄位與未驗證的手機號碼於 UserInfo 與 Profile 均回傳 null
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員未填寫生日且手機號碼 "0912345678" 尚未驗證
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field        | required | purpose    |
      | nickname     | true     | 顯示名稱     |
      | birthday     | false    | 生日優惠     |
      | phone_number | false    | 聯絡電話     |
    When 會員對第三方應用 "field-consent-app" 發起授權並勾選欄位 "nickname、birthday、phone_number" 同意
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應的欄位 "birthday" 應為 null
    And 資料回應的欄位 "phone_number" 應為 null
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應的欄位 "birthday" 應為 null
    And 資料回應的欄位 "phone_number" 應為 null
    When 該會員完成手機號碼驗證
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應的欄位 "phone_number" 應為 "0912345678"

  Scenario: 無變更時（含先前取消部分選填欄位）再次授權不應重複詢問
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose  |
      | nickname  | true     | 顯示名稱   |
      | email     | false    | 寄送通知   |
      | education | false    | 學歷媒合   |
    When 會員對第三方應用 "field-consent-app" 發起授權並僅勾選欄位 "nickname、email" 同意
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應直接核發授權碼

  Scenario Outline: 應用核准變更後須重新同意，拒絕不影響既有授權、同意後更新生效
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員已填寫暱稱 "王大明"、學歷 "碩士"、通訊地址 "台北市信義區信義路五段7號" 與職稱 "工程師"
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose  |
      | nickname  | true     | 顯示名稱   |
      | email     | false    | 寄送通知   |
      | education | false    | 學歷媒合   |
    When 會員對第三方應用 "field-consent-app" 發起授權並僅勾選欄位 "nickname、email" 同意
    And 第三方應用 "field-consent-app" 將欄位設定變更為 "<變更類型>"
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應回傳 consent_required
    When 會員對第三方應用 "field-consent-app" 再次發起授權並按下拒絕
    Then 應導回第三方 redirect_uri 且 error 為 "access_denied"
    When 以原本取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname、email、email_verified" 且不包含 "address、education"
    When 會員對第三方應用 "field-consent-app" 再次發起授權並勾選 "<新同意欄位>" 完成重新同意
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應直接核發授權碼
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "<預期新欄位>"

    Examples:
      | 變更類型   | 新同意欄位                | 預期新欄位                             |
      | 新增選填欄位 | nickname、email、address   | sub、account_type、nickname、email、address |
      | 選填改必要  | nickname、email、education | sub、account_type、nickname、email、education |
      | 變更使用目的 | nickname、email           | sub、account_type、nickname、email    |

  Scenario: 應用移除欄位後，既有 Token 立即停止回傳該欄位
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員已填寫暱稱 "王大明"、學歷 "碩士"、通訊地址 "台北市信義區信義路五段7號" 與職稱 "工程師"
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose  |
      | nickname  | true     | 顯示名稱   |
      | education | false    | 學歷媒合   |
    When 會員對第三方應用 "field-consent-app" 發起授權並勾選欄位 "nickname、education" 同意
    And 第三方應用 "field-consent-app" 移除已核准欄位 "education"
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname" 且不包含 "education"
    And 資料回應的欄位 "nickname" 應為 "王大明"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、nickname" 且不包含 "education"
    And 資料回應的欄位 "nickname" 應為 "王大明"

  Scenario: 第一方應用程式（Implicit 與 Session Cookie）完全不受第三方欄位授權限制
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 取得僅含範疇 "openid、profile、email" 的 Access Token
    When 以第一方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、email、displayName、status、authSource、createdAt"
    When 以第一方 Session Cookie 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、email、displayName、status、authSource、createdAt"

  Scenario: 已連結應用程式列出授權欄位，會員可個別收回選填欄位並驗證必要欄位與邊界錯誤碼
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示名稱   |
      | email    | false    | 寄送通知   |
    When 會員對第三方應用 "field-consent-app" 發起授權並勾選欄位 "nickname、email" 同意
    And 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱  |
      | email    | Email | false    | 寄送通知  |
    When 會員持第三方 Access Token 嘗試收回應用 "field-consent-app" 的欄位 "email"
    Then 回應狀態碼應為 403
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "email"
    Then 回應狀態碼應為 204
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname" 且不包含 "email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、nickname" 且不包含 "email"
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "email"
    Then 回應狀態碼應為 404
    When 會員以 Session Cookie 嘗試收回應用 "field-consent-app" 的必要欄位 "nickname"
    Then 回應狀態碼應為 400
    And 回應 ProblemDetails type 應為 "https://auth.1111.com.tw/errors/required-field-cannot-be-revoked"
    When 會員以 Session Cookie 嘗試收回應用 "field-consent-app" 的非法欄位 "invalid_field"
    Then 回應狀態碼應為 400
    When 會員以 Session Cookie 嘗試收回不存在的應用授權欄位 "email"
    Then 回應狀態碼應為 404
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname"

  Scenario: 第三方應用無欄位設定時，UserInfo 與 Profile 不洩漏資料與內部欄位
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "no-fields-app" 未核准任何欄位設定
    When 會員對第三方應用 "no-fields-app" 發起授權並勾選欄位 "" 同意
    And 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type" 且不包含 "nickname、email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id" 且不包含 "nickname、email、status、authSource、createdAt、updatedAt"

  Scenario: 會員暱稱與 Email 為空字串或純空白時，授權後回傳 null 且 email_verified 為 false，ID Token 不含 email
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 該會員的暱稱與 Email 皆為空白字串
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱  |
      | email    | false    | 寄送通知  |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email_verified" 且不包含 "email"
    And 第三方 ID Token 的 email_verified 應為 false
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email_verified" 且不包含 "email"
    And 第三方 ID Token 的 email_verified 應為 false
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應的欄位 "nickname" 應為 null
    And 資料回應的欄位 "email" 應為 null
    And 資料回應的欄位 "email_verified" 應為 false
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應的欄位 "nickname" 應為 null
    And 資料回應的欄位 "email" 應為 null

  Scenario: 應用已移除的欄位呼叫個別收回 API 應回傳 404
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose |
      | nickname  | true     | 顯示名稱  |
      | education | false    | 學歷媒合  |
    When 會員對第三方應用 "field-consent-app" 發起授權並勾選欄位 "nickname、education" 同意
    And 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field     | label | required | purpose |
      | nickname  | 暱稱   | true     | 顯示名稱  |
      | education | 學歷   | false    | 學歷媒合  |
    When 第三方應用 "field-consent-app" 移除已核准欄位 "education"
    And 會員以 Session Cookie 嘗試收回應用 "field-consent-app" 的選填欄位 "education"
    Then 回應狀態碼應為 404

  Scenario: 第三方會員同意 Email 時換票與續約 ID Token 含 email，收回 Email 後續約與再換票均不含 email
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    And 第三方 ID Token 的 email_verified 應為 true
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    And 第三方 ID Token 的 email_verified 應為 true
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |
      | email    | Email | false    | 寄送通知 |
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "email"
    Then 回應狀態碼應為 204
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 會員對第三方應用 "field-consent-app" 重新發起含 offline_access 的授權並直接換票
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"

  Scenario: 第三方會員取消勾選 Email 時，換票與續約取得的 ID Token 均不含 email 與 email_verified
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "consent-email-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "consent-email-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 以第三方 Refresh Token 對應用 "consent-email-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"

  Scenario: 第三方應用未申請 Email 時，換票與續約取得的 ID Token 均不含 email 與 email_verified
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "consent-email-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    And 第三方應用 "no-email-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
    When 會員對第三方應用 "consent-email-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 以第三方 Refresh Token 對應用 "consent-email-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 會員對第三方應用 "no-email-app" 發起含 offline_access 的授權並勾選欄位 "nickname" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 以第三方 Refresh Token 對應用 "no-email-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"

  Scenario: 第一方應用程式換票與續約的 ID Token 維持包含 email 與 email_verified
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 已以 Client "member-web-spa" 取得 Authorization Code
    When 以 Client "member-web-spa" 及正確的 code_verifier 兌換 Token
    Then 回應狀態碼應為 200
    And 第一方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 以 Refresh Token 續約
    Then 回應狀態碼應為 200
    And 第一方 ID Token 應包含欄位 "account_type、email、email_verified"

  Scenario Outline: 同意畫面取得後需要重問的變更發生時，送出舊畫面不記錄未顯示內容且再次詢問
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose |
      | nickname  | true     | 顯示名稱 |
      | email     | false    | 寄送通知 |
      | education | false    | 學歷媒合 |
    When 會員對第三方應用 "field-consent-app" 發起授權並取得同意資訊
    Then 回應狀態碼應為 200
    When 第三方應用 "field-consent-app" 將欄位設定變更為 "<變更類型>"
    And 會員以同一個 consent_id 再次取得同意資訊
    Then 回應狀態碼應為 200
    And 同意資訊的欄位清單應符合：
      | field     | label | required | purpose | isFilled |
      | nickname  | 暱稱   | true     | 顯示名稱 | true     |
      | email     | Email | false    | 寄送通知 | true     |
      | education | 學歷   | false    | 學歷媒合 | false    |
    When 會員送出已取得的同意表單並勾選欄位 "nickname、email、education"
    Then 授權端點應再次要求同意而非直接核發授權碼
    And 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應回傳 consent_required
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field     | label | required | purpose |
      | nickname  | 暱稱   | true     | 顯示名稱 |
      | email     | Email | false    | 寄送通知 |
      | education | 學歷   | false    | 學歷媒合 |
    When 會員以新的 consent_id 取得同意資訊
    Then 回應狀態碼應為 200
    And 同意資訊應包含變更類型 "<變更類型>" 的新設定
    When 會員送出已取得的同意表單並勾選欄位 "<新同意欄位>"
    Then 授權端點應直接核發授權碼
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出變更類型 "<變更類型>" 的授權欄位

    Examples:
      | 變更類型     | 新同意欄位                          |
      | 核准新增必要欄位 | nickname、email、education、job_title |
      | 變更使用目的   | nickname、email、education           |
      | 選填改必要   | nickname、email、education           |
      | 新增選填欄位   | nickname、email、education、address   |

  Scenario: 7 欄各自 200 字不重複規律目的時，consent_id 長度小於 7000 且可正常取得同意資訊並核發授權碼
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准 7 欄各自 200 字不重複目的的欄位設定
    When 會員對第三方應用 "field-consent-app" 發起授權並取得同意資訊
    Then 回應狀態碼應為 200
    And 取得的 consent_id 長度應小於 7000
    When 會員送出已取得的同意表單並勾選欄位 "nickname、email、birthday、education、job_title、address、phone_number"
    Then 授權端點應直接核發授權碼

  Scenario: 同意 Email 後，應用移除 Email，再續約取得之 ID Token 不含 email 與 email_verified
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 第三方應用 "field-consent-app" 移除已核准欄位 "email"
    And 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"

  Scenario: 重新同意時取消先前同意的 Email，視為收回並立即停止提供
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose |
      | nickname  | true     | 顯示名稱 |
      | email     | false    | 寄送通知 |
      | education | false    | 學歷媒合 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 第三方應用 "field-consent-app" 將欄位設定變更為 "新增選填欄位"
    And 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、address" 同意且換票
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname" 且不包含 "email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "id、nickname" 且不包含 "email"
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |
      | address  | 通訊地址 | false    | 寄送實體文件 |
    And 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應直接核發授權碼

  Scenario: 選填改必要且會員尚未重新同意時，清單仍顯示選填且可個別收回
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field     | required | purpose |
      | nickname  | true     | 顯示名稱 |
      | education | false    | 學歷媒合 |
    When 會員對第三方應用 "field-consent-app" 發起授權並勾選欄位 "nickname、education" 同意
    And 第三方應用 "field-consent-app" 將欄位設定變更為 "選填改必要"
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field     | label | required | purpose |
      | nickname  | 暱稱   | true     | 顯示名稱 |
      | education | 學歷   | false    | 學歷媒合 |
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "education"
    Then 回應狀態碼應為 204

  Scenario: 同意期間應用移除欄位後送出舊畫面，直接核發授權碼且清單與 ID Token 不含該欄位
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起授權並取得同意資訊
    Then 回應狀態碼應為 200
    When 第三方應用 "field-consent-app" 移除已核准欄位 "email"
    And 會員送出已取得的同意表單並勾選欄位 "nickname、email"
    Then 授權端點應直接核發授權碼
    When 以取得的授權碼對應用 "field-consent-app" 換票
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |

  Scenario: 同意期間必要改選填後送出舊畫面，直接核發授權碼、清單顯示選填且可個別收回
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | true     | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起授權並取得同意資訊
    Then 回應狀態碼應為 200
    When 第三方應用 "field-consent-app" 將欄位 "email" 改為選填
    And 會員送出已取得的同意表單並勾選欄位 "nickname、email"
    Then 授權端點應直接核發授權碼
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |
      | email    | Email | false    | 寄送通知 |
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "email"
    Then 回應狀態碼應為 204

  Scenario: 舊格式 consent_id 一律視為無效，GET 與 POST 回傳 400 且不寫入同意紀錄
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    And 持有以舊格式簽發的 consent_id
    When 以該 consent_id 呼叫 GET 同意資訊
    Then 回應狀態碼應為 400
    When 以該 consent_id 送出同意決定 "approve"
    Then 回應狀態碼應為 400
    When 以該 consent_id 送出同意決定 "deny"
    Then 回應狀態碼應為 400
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用程式清單應不包含 "field-consent-app"

  Scenario Outline: 移除欄位後再次核准，無論是否曾經同意或目的異同，未重新同意前均不提供且須重問
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "<初始同意欄位>" 同意且換票
    And 第三方應用 "field-consent-app" 移除已核准欄位 "email"
    And 第三方應用 "field-consent-app" 重新核准欄位 "email"，必要 "<新必要>"，目的 "<新目的>"
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應回傳 consent_required
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname" 且不包含 "email、email_verified"

    Examples:
      | 初始同意欄位         | 新必要 | 新目的   |
      | nickname、email | false | 寄送通知 |
      | nickname、email | true  | 寄送通知 |
      | nickname、email | false | 行銷通知 |
      | nickname       | false | 寄送通知 |

  Scenario: 移除欄位後再次核准並重新同意後，恢復提供且不再重複詢問
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | false    | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    And 第三方應用 "field-consent-app" 移除已核准欄位 "email"
    And 第三方應用 "field-consent-app" 重新核准欄位 "email"，必要 "false"，目的 "寄送通知"
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應回傳 consent_required
    When 會員對第三方應用 "field-consent-app" 再次發起授權並勾選 "nickname、email" 完成重新同意
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應直接核發授權碼
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 以取得的第三方 Access Token 呼叫 GET /connect/userinfo
    Then 回應狀態碼應為 200
    And 資料回應應包含欄位 "sub、account_type、nickname、email、email_verified"

  Scenario: 必要欄位改為選填且未收回時再改回必要，無須重問且繼續提供並恢復為不可收回
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | true     | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    And 第三方應用 "field-consent-app" 將欄位 "email" 改為選填
    And 第三方應用 "field-consent-app" 將欄位 "email" 改為必要
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應直接核發授權碼
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type、email、email_verified"
    When 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |
      | email    | Email | true     | 寄送通知 |
    When 會員以 Session Cookie 嘗試收回應用 "field-consent-app" 的必要欄位 "email"
    Then 回應狀態碼應為 400

  Scenario: 必要欄位改為選填且已收回後再改回必要，不提供且須重新詢問
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 第三方應用 "field-consent-app" 已核准下列欄位設定：
      | field    | required | purpose |
      | nickname | true     | 顯示名稱 |
      | email    | true     | 寄送通知 |
    When 會員對第三方應用 "field-consent-app" 發起含 offline_access 的授權並勾選欄位 "nickname、email" 同意且換票
    And 第三方應用 "field-consent-app" 將欄位 "email" 改為選填
    And 會員查詢已連結應用程式清單
    Then 回應狀態碼應為 200
    And 已連結應用 "field-consent-app" 應列出授權欄位：
      | field    | label | required | purpose |
      | nickname | 暱稱   | true     | 顯示名稱 |
      | email    | Email | false    | 寄送通知 |
    When 會員以 Session Cookie 收回應用 "field-consent-app" 的選填欄位 "email"
    Then 回應狀態碼應為 204
    When 第三方應用 "field-consent-app" 將欄位 "email" 改為必要
    Then 以第三方應用 "field-consent-app" 帶 prompt=none 發起授權應回傳 consent_required
    When 以第三方 Refresh Token 對應用 "field-consent-app" 續約
    Then 第三方 ID Token 應包含欄位 "account_type" 且不包含 "email、email_verified"

  Scenario Outline: 票證格式損毀或缺少 ApprovedFields 時，GET 與 POST 皆回傳 400 而非 500
    Given 會員已登入且持有有效的主網域 Session Cookie
    And 持有 "<票證異常類型>" 的 consent_id
    When 以該 consent_id 呼叫 GET 同意資訊
    Then 回應狀態碼應為 400
    When 以該 consent_id 送出同意決定 "approve"
    Then 回應狀態碼應為 400
    When 以該 consent_id 送出同意決定 "deny"
    Then 回應狀態碼應為 400

    Examples:
      | 票證異常類型                 |
      | v2 金鑰加密但非 Brotli 資料    |
      | v2 金鑰加密但缺少 ApprovedFields |
