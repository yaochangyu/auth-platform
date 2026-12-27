Feature: 管理後台會員資料欄位申請與上線後變更審核
  身為平台管理員
  我希望在審核應用程式與已上線應用欄位變更時檢視逐欄必要/選填與使用目的
  並能核准讓新設定生效或退件保留原生效設定且寫入稽核紀錄

  Background:
    Given 初始化 Admin API 測試伺服器

  Scenario: 管理員檢視待審核專案詳情包含申請的會員資料欄位
    Given 平台上有應用專案 "FieldApp"，擁有者 "Alice"，狀態 "PendingReview"
    And 專案 "FieldApp" 具有 "pending" 階段的欄位設定：
      | field    | required | purpose            |
      | nickname | true     | 顯示您的公開暱稱   |
      | email    | false    | 寄送活動通知信件   |
    When 管理員 "Root" 查看專案 "FieldApp" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的欄位變更狀態應為 "None"
    And 詳情的待審欄位應包含：
      | field    | required | purpose            |
      | nickname | true     | 顯示您的公開暱稱   |
      | email    | false    | 寄送活動通知信件   |

  Scenario: 核准初始待審核專案後申請欄位轉為生效中
    Given 平台上有應用專案 "FieldApp"，擁有者 "Alice"，狀態 "PendingReview"
    And 專案 "FieldApp" 具有 "pending" 階段的欄位設定：
      | field    | required | purpose          |
      | nickname | true     | 顯示您的公開暱稱 |
    When 管理員 "Root" 將專案 "FieldApp" 的狀態改為 "Active"，原因 "准予上線"
    Then 回應狀態碼應為 200
    And 檢視專案 "FieldApp" 的生效中欄位應包含：
      | field    | required | purpose          |
      | nickname | true     | 顯示您的公開暱稱 |
    And 檢視專案 "FieldApp" 的待審欄位應有 0 筆

  Scenario: 退件初始待審核專案時申請欄位維持於待審且不轉為生效中
    Given 平台上有應用專案 "FieldApp"，擁有者 "Alice"，狀態 "PendingReview"
    And 專案 "FieldApp" 具有 "pending" 階段的欄位設定：
      | field    | required | purpose          |
      | nickname | true     | 顯示您的公開暱稱 |
    When 管理員 "Root" 將專案 "FieldApp" 的狀態改為 "Rejected"，原因 "請補充說明"
    Then 回應狀態碼應為 200
    And 檢視專案 "FieldApp" 的生效中欄位應有 0 筆
    And 檢視專案 "FieldApp" 的待審欄位應包含：
      | field    | required | purpose          |
      | nickname | true     | 顯示您的公開暱稱 |

  Scenario: 管理員可依待審欄位變更狀態篩選應用程式
    Given 平台上有應用專案 "NormalApp"，擁有者 "Alice"，狀態 "Active"
    And 平台上有應用專案 "ChangeApp"，擁有者 "Bob"，狀態 "Active"
    And 專案 "ChangeApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查詢欄位變更狀態為 "PendingReview" 的應用程式
    Then 回應狀態碼應為 200
    And 欄位變更清單應包含專案 "ChangeApp" 且不包含專案 "NormalApp"，且皆為 "PendingReview"

  Scenario: 管理員核准已上線應用的欄位變更申請並寫入稽核紀錄
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 200
    And 詳情的欄位變更狀態應為 "None"
    And 詳情的待審欄位應有 0 筆
    And 詳情的生效中欄位應包含：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 最新稽核紀錄應為管理員 "Root" 對專案 "LiveApp" 執行 "application.field_change_approve"，且包含變更前後內容

  Scenario: 管理員退件已上線應用的欄位變更申請時保留原生效設定與待審欄位並寫入稽核紀錄
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field   | required | purpose      |
      | address | true     | 收集居住地址 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 退件專案 "LiveApp" 的欄位變更申請，原因 "通訊地址非必要功能所需"
    Then 回應狀態碼應為 200
    And 詳情的欄位變更狀態應為 "Rejected"
    And 詳情的欄位變更退件原因應為 "通訊地址非必要功能所需"
    And 詳情的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 詳情的待審欄位應包含：
      | field   | required | purpose      |
      | address | true     | 收集居住地址 |
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 最新稽核紀錄應為管理員 "Root" 對專案 "LiveApp" 執行 "application.field_change_reject"，且原因為 "通訊地址非必要功能所需"

  Scenario: 退件欄位變更申請未填寫或純空白原因時回傳 400
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 退件專案 "LiveApp" 的欄位變更申請，原因 ""
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "reason"
    When 管理員 "Root" 以純空白原因退件專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "reason"

  Scenario: 停用中的應用程式即使有待審欄位變更仍不可審核
    Given 平台上有應用專案 "SuspendedApp"，擁有者 "Alice"，狀態 "Suspended"
    And 專案 "SuspendedApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 核准專案 "SuspendedApp" 的欄位變更申請
    Then 回應狀態碼應為 409

  Scenario: 無待審欄位變更的應用程式不可呼叫欄位變更審核端點
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    When 管理員 "Root" 核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 409

  Scenario: 一般會員無法審核欄位變更申請
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    And 存在一般會員 "Eve"
    When 一般會員 "Eve" 嘗試核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 403

  Scenario: 核准已上線應用欄位變更後，只有新加入的欄位設定 added_at，既有欄位保留原值
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 推進時間並由管理員 "Root" 核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 200
    And 專案 "LiveApp" 生效中欄位 "nickname" 的 added_at 應為 null
    And 專案 "LiveApp" 生效中欄位 "phone_number" 的 added_at 應不為 null

  Scenario: 載入後開發者重送欄位變更，管理員以舊版本核准應回傳 409 且狀態、生效設定、稽核紀錄與通知皆不變
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者重送專案 "LiveApp" 的欄位變更申請：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |
    And 管理員 "Root" 使用記錄的版本核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 詳情的欄位變更狀態應為 "PendingReview"
    And 詳情的生效中欄位應有 1 筆
    And 詳情的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 詳情的待審欄位應包含：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

  Scenario: 載入後開發者重送欄位變更，管理員以舊版本退件應回傳 409 且狀態、生效設定、稽核紀錄與通知皆不變
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者重送專案 "LiveApp" 的欄位變更申請：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |
    And 管理員 "Root" 使用記錄的版本退件專案 "LiveApp" 的欄位變更申請，原因 "舊版退件原因"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 詳情的欄位變更狀態應為 "PendingReview"
    And 詳情的欄位變更退件原因應為 null
    And 詳情的生效中欄位應有 1 筆
    And 詳情的待審欄位應包含：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

  Scenario: 開發者重送欄位變更後，管理員重新載入取得新版本並核准成功
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者重送專案 "LiveApp" 的欄位變更申請：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |
    And 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的版本識別應與先前記錄的版本不同
    And 記錄詳情的版本識別
    When 管理員 "Root" 使用記錄的版本核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 200
    And 回應的欄位變更審核版本識別應等於再次查詢詳情的版本識別
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 詳情的欄位變更狀態應為 "None"
    And 詳情的生效中欄位應包含：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | address  | true     | 寄送實體通知 |

  Scenario Outline: 欄位變更審核未帶版本識別時回傳 400
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 送出版本為 "<版本>" 的欄位變更 "<決定>" 請求給專案 "LiveApp"，原因 "<原因>"
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "reviewVersion"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 詳情的欄位變更狀態應為 "PendingReview"
    And 詳情的待審欄位應包含：
      | field        | required | purpose      |
      | phone_number | false    | 簡訊安全通知 |
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 稽核紀錄應有 0 筆

    Examples:
      | 決定    | 原因       | 版本   |
      | Approve |            | <省略> |
      | Reject  | 請補充說明 | <省略> |
      | Approve |            |        |

  Scenario: 待審欄位不變但生效中欄位被移除，管理員以舊版本核准應回傳 409
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "approved" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | nickname     | true     | 顯示暱稱     |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者移除專案 "LiveApp" 生效中的欄位 "nickname"
    And 管理員 "Root" 使用記錄的版本核准專案 "LiveApp" 的欄位變更申請
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"

  @stale-review-lock
  Scenario: 取得應用列鎖期間專案內容被修改提交後，以舊版本核准欄位變更應回傳 409
    Given 平台上有應用專案 "LiveApp"，擁有者 "Alice"，狀態 "Active"
    And 專案 "LiveApp" 具有 "pending" 階段的欄位設定：
      | field        | required | purpose      |
      | phone_number | false    | 簡訊安全通知 |
    And 專案 "LiveApp" 的欄位變更狀態為 "PendingReview"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    Given 測試連線先鎖住專案 "LiveApp" 並修改用途（尚未提交）
    When 管理員 "Root" 使用記錄的版本非同步送出核准專案 "LiveApp" 的欄位變更申請
    And 等到核准請求進入等待應用鎖後提交測試交易
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    When 管理員 "Root" 查看專案 "LiveApp" 的詳情
    Then 詳情的欄位變更狀態應為 "PendingReview"
    When 管理員 "Root" 查詢專案 "LiveApp" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
