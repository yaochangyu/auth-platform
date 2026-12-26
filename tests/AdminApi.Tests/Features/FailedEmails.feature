Feature: 寄送失敗的信件清單
  身為平台管理員
  我希望在管理後台看到寄送失敗的系統信件
  以便郵件服務中斷時能及早發現

  # #172；契約 docs/specs/admin-api-v1.yaml 的 GET /api/v1/admin/failed-emails。
  # 資料庫由所有情境共用，只斷言本情境寫入的收件者。

  Background:
    Given 初始化 Admin API 測試伺服器

  Scenario: 只列出寄送失敗的信件，並區分重試中與已放棄
    Given outbox 有下列信件
      | 代號     | 已寄出 | 嘗試次數 | 失敗次數 | 上限 | 錯誤訊息     |
      | 重試中   | 否     | 2        | 2        | 20   | smtp-secret  |
      | 已放棄   | 否     | 5        | 5        | 5    | smtp-secret  |
      | 中斷用盡 | 否     | 5        | 0        | 5    |              |
      | 重試成功 | 是     | 3        | 2        | 5    |              |
      | 尚未寄送 | 否     | 0        | 0        | 5    |              |
      | 寄送中   | 否     | 1        | 0        | 5    |              |
    When 管理員 "Root" 查詢寄送失敗清單
    Then 回應狀態碼應為 200
    And 清單中 "重試中" 的狀態應為 "Retrying"，嘗試次數 2，上限 20
    And 清單中 "已放棄" 的狀態應為 "Exhausted"，嘗試次數 5，上限 5
    And 清單中 "中斷用盡" 的狀態應為 "Exhausted"，嘗試次數 5，上限 5
    And 清單不應包含 "重試成功"
    And 清單不應包含 "尚未寄送"
    And 清單不應包含 "寄送中"

  Scenario: 回應只含約定欄位，不含信件內文與錯誤訊息
    Given outbox 有下列信件
      | 代號   | 已寄出 | 嘗試次數 | 失敗次數 | 上限 | 錯誤訊息    |
      | 已放棄 | 否     | 5        | 5        | 5    | smtp-secret |
    When 管理員 "Root" 查詢寄送失敗清單
    Then 回應狀態碼應為 200
    And 清單中 "已放棄" 的欄位應只有 "id,toEmail,subject,status,attemptCount,maxRetries,createdAt,lastAttemptAt"
    And 清單中 "已放棄" 的主旨、建立時間與最後嘗試時間應與寫入的相同
    And 回應內容不應包含 "body-secret"
    And 回應內容不應包含 "smtp-secret"

  Scenario: 依建立時間由新到舊排序並分頁
    Given outbox 有下列信件
      | 代號 | 已寄出 | 嘗試次數 | 失敗次數 | 上限 | 錯誤訊息 |
      | 較舊 | 否     | 5        | 5        | 5    | x        |
      | 較新 | 否     | 5        | 5        | 5    | x        |
    When 管理員 "Root" 查詢寄送失敗清單
    Then 清單中 "較新" 應排在 "較舊" 之前
    When 管理員 "Root" 查詢寄送失敗清單第 1 頁，每頁 1 筆
    Then 寄送失敗清單第 1 頁（每頁 1 筆）應只有 "較新"
    When 管理員 "Root" 查詢寄送失敗清單第 2 頁，每頁 1 筆
    Then 寄送失敗清單第 2 頁（每頁 1 筆）應只有 "較舊"

  Scenario: 頁碼超大時回空清單，不因整數溢位而出錯
    When 管理員 "Root" 查詢寄送失敗清單第 2147483647 頁，每頁 50 筆
    Then 回應狀態碼應為 200
    And 寄送失敗清單應為空

  Scenario Outline: 只有管理員能查詢寄送失敗清單
    When 以 <身分> 查詢寄送失敗清單
    Then 回應狀態碼應為 <狀態碼>

    Examples:
      | 身分     | 狀態碼 |
      | 未登入   | 401    |
      | 一般會員 | 403    |

  Scenario: 已啟用二階段驗證的超級管理員可以查詢
    Given "Sam" 是已啟用 Authenticator 的超級管理員
    When 超級管理員 "Sam" 查詢寄送失敗清單
    Then 回應狀態碼應為 200

  # 審核通知信由 admin-api 寫入、identity-api 派送：屬通知類，要撐得過長時間中斷。
  Scenario Outline: 審核結果通知信在郵件服務中斷 8 小時後仍會寄出
    Given 平台上有應用專案 "P1"，擁有者 "Alice"，狀態 "PendingReview"
    When 管理員 "Root" 將專案 "P1" 的狀態改為 "<狀態>"，原因 "審核完成"
    And 審核通知信在郵件服務中斷 8 小時期間派送
    Then 審核通知信應在服務恢復後寄出

    Examples:
      | 狀態     |
      | Active   |
      | Rejected |
