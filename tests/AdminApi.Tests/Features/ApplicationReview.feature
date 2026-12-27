Feature: 全平台應用程式審核與緊急斷路器
  身為平台管理員
  我希望檢視所有應用程式並在發現濫用或外洩時一鍵停用
  以便立即阻斷該應用程式的所有存取，且不影響其他應用程式

  Background:
    Given 初始化 Admin API 測試伺服器

  Scenario: 管理員檢視所有開發者建立的應用程式並依狀態篩選
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 ""
    Then 回應狀態碼應為 200
    And 清單應包含專案 "A1、B1"
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 "PendingReview"
    Then 清單應包含專案 "B1" 且不包含專案 "A1"

  Scenario: 管理員檢視單一應用程式詳情
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    When 管理員 "Root" 查看專案 "A1" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的擁有者應為 "Alice"

  Scenario: 管理員檢視單一應用程式詳情包含 OAuth 客戶端類型與申請資料
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "PendingReview"
    And 專案 "A1" 已建立待審核 OAuth Client，Redirect URI "https://app.example.com/callback"、範疇 "openid、profile"
    When 管理員 "Root" 查看專案 "A1" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的客戶端類型應為 "Confidential"
    And 詳情應包含申請用途 "串接平台登入與個人資料讀取"、團隊 "測試研發團隊"、Redirect URI "https://app.example.com/callback"、範疇 "openid、profile"

  Scenario: 審核通過待審核的應用程式時解除待審核標記並寄出核准通知信
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全，准予上線"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"
    And 回應的專案審核備註應為 "資料齊全，准予上線"
    And 專案 "B1" 的 OAuth Client 不應標記為待審核
    And 應寄出 核准 通知信給 "dev@example.com"，主旨應用為 "B1"，內容包含 "資料齊全，准予上線"
    And 通知信內容應包含審核時間

  Scenario: 退件待審核的應用程式時記錄退件原因、維持 Client 待審核並寄出退件通知信
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Rejected"，原因 "缺少隱私權政策連結"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Rejected"
    And 回應的專案審核備註應為 "缺少隱私權政策連結"
    And 專案 "B1" 的 OAuth Client 應仍標記為待審核
    And 應寄出 退件 通知信給 "dev@example.com"，主旨應用為 "B1"，內容包含 "缺少隱私權政策連結"
    And 通知信內容應包含審核時間

  Scenario: 審核通過不填備註時通知信仍包含審核時間且不含審核備註
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 ""
    Then 回應狀態碼應為 200
    And 應寄出 核准 通知信給 "dev@example.com"，主旨應用為 "B1"，內容包含 "B1"
    And 通知信內容應包含審核時間
    And 通知信內容不應包含 "審核備註："

  Scenario: UTC 跨日換算台北時間時審核結果通知信顯示正確日期與時間
    Given 測試時鐘設定為 UTC "2099-12-31T16:30:00Z"
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Active"，原因 ""
    Then 回應狀態碼應為 200
    And 通知信內容應包含審核時間
    And 通知信內容應包含 "審核時間：2100-01-01 00:30:00（台北時間）"

  Scenario Outline: 狀態變更的欄位不合法時拒絕
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "<初始狀態>"
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "<狀態>"，原因 "<原因>"
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "<欄位>"
    And 不應寄出任何審核通知信

    Examples:
      | 初始狀態      | 狀態          | 原因 | 欄位   |
      | Active        | Suspended     |      | reason |
      | PendingReview | Rejected      |      | reason |
      | Active        | PendingReview | 重審 | status |

  Scenario Outline: 非待審核或已退件狀態不允許不合法的狀態轉換
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "<初始狀態>"
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "<目標狀態>"，原因 "不合流程的操作"
    Then 回應狀態碼應為 409
    And 不應寄出任何審核通知信

    Examples:
      | 初始狀態  | 目標狀態  |
      | Active    | Rejected  |
      | Suspended | Rejected  |
      | Rejected  | Active    |
      | Rejected  | Suspended |

  Scenario: 待審核的應用程式不可直接停用，應回傳 409 並維持待審核狀態
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Suspended"，原因 "不合流程的操作"
    Then 回應狀態碼應為 409
    And 專案 "B1" 的狀態仍為 "PendingReview"
    And 專案 "B1" 的 OAuth Client 應仍標記為待審核
    And 專案 "B1" 的 OAuth Client 未被標記為停用
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

  Scenario: 未帶 status 欄位的狀態變更請求應回傳 400 並維持待審核狀態
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    When 管理員 "Root" 送出未帶 status 的狀態變更請求給專案 "B1"，原因 "probe"
    Then 回應狀態碼應為 400
    And 專案 "B1" 的狀態仍為 "PendingReview"
    And 不應寄出任何審核通知信

  Scenario: 查看不存在的應用程式回傳 404
    When 管理員 "Root" 查看不存在的應用程式
    Then 回應狀態碼應為 404

  Scenario: 狀態沒有改變時回傳 409
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Active"，原因 ""
    Then 回應狀態碼應為 409

  Scenario: 停用應用程式時斷路器即時作廢所有 API Key、授權與 Token
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    And 專案 "A1" 有 2 把有效的 API Key
    And 專案 "A1" 已建立 OAuth Client，並有 3 筆授權與 4 個 Token
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Suspended"，原因 "涉嫌濫用"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Suspended"
    And 斷路器回報作廢 2 把 API Key、3 筆授權、4 個 Token
    And 專案 "A1" 的所有 API Key 都已撤銷
    And 專案 "A1" 的所有授權與 Token 都已撤銷
    And 專案 "A1" 的 OAuth Client 已被標記為停用
    And 不應寄出任何審核通知信

  Scenario: 停用只影響該專案，不影響其他專案
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    And 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "Active"
    And 專案 "A1" 有 1 把有效的 API Key
    And 專案 "B1" 有 1 把有效的 API Key
    And 專案 "B1" 已建立 OAuth Client，並有 1 筆授權與 1 個 Token
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Suspended"，原因 "涉嫌濫用"
    Then 專案 "B1" 的 API Key、授權與 Token 都仍然有效
    And 專案 "B1" 的 OAuth Client 未被標記為停用

  Scenario: 尚未設定 OAuth Client 的應用程式也能停用
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    And 專案 "A1" 有 1 把有效的 API Key
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Suspended"，原因 "涉嫌濫用"
    Then 回應狀態碼應為 200
    And 斷路器回報作廢 1 把 API Key、0 筆授權、0 個 Token
    And 專案 "A1" 的所有 API Key 都已撤銷

  Scenario: 取消停用只解除 Client 的停用標記，已作廢的資料不會復原
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    And 專案 "A1" 有 1 把有效的 API Key
    And 專案 "A1" 已建立 OAuth Client，並有 1 筆授權與 1 個 Token
    And 管理員 "Root" 已將專案 "A1" 停用
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Active"，原因 "誤判，已確認安全"
    Then 回應狀態碼應為 200
    And 專案 "A1" 的 OAuth Client 未被標記為停用
    And 不應寄出任何審核通知信
    And 專案 "A1" 的所有 API Key 都已撤銷
    And 專案 "A1" 的所有授權與 Token 都已撤銷

  Scenario Outline: 應用程式清單頁碼超大時回空清單，不因整數溢位而出錯或錯頁
    Given 平台上有應用專案 "A1"，擁有者 "Alice"，狀態 "Active"
    When 管理員 "Root" 查詢全平台應用程式，每頁 <每頁> 筆、第 <頁碼> 頁
    Then 回應狀態碼應為 200
    And 全平台應用程式清單目前頁面應有 0 筆
    And 回應的總筆數應至少為 1
    And 回應的分頁資訊應為每頁 <每頁> 筆、第 <頁碼> 頁

    Examples:
      | 每頁 | 頁碼       |
      | 20   | 2147483647 |
      | 32   | 134217729  |

  Scenario: 載入待審專案後內容被重送更新，管理員以舊版本核准應回傳 409 且狀態、審核紀錄與通知皆不變
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者重送專案 "B1" 的申請內容，申請用途改為 "更新後的業務用途說明"
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "准予上線"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    And 專案 "B1" 的狀態仍為 "PendingReview"
    And 專案 "B1" 的 OAuth Client 應仍標記為待審核
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

  Scenario: 載入待審專案後內容被重送更新，管理員以舊版本退件應回傳 409 且狀態、審核紀錄與通知皆不變
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者重送專案 "B1" 的申請內容，申請用途改為 "更新後的業務用途說明"
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Rejected"，原因 "舊版退件"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    And 專案 "B1" 的狀態仍為 "PendingReview"
    And 專案 "B1" 的 OAuth Client 應仍標記為待審核
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

  Scenario: 退件後開發者重送新內容，管理員重新載入取得新版本並核准成功
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 管理員 "Root" 將專案 "B1" 的狀態改為 "Rejected"，原因 "請補充說明"
    Then 回應狀態碼應為 200
    When 開發者重送專案 "B1" 的申請內容，申請用途改為 "已補充完整業務說明"
    And 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的版本識別應與先前記錄的版本不同
    And 記錄詳情的版本識別
    When 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "資料齊全，准予上線"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"
    And 回應的應用程式版本識別應等於再次查詢詳情的版本識別
    And 專案 "B1" 的 OAuth Client 不應標記為待審核
    When 管理員 "Root" 查詢全平台應用程式
    Then 清單中所有專案的版本識別應為空字串

  Scenario Outline: 審核待審專案未帶版本識別時回傳 400
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 送出版本為 "<版本>" 的狀態變更請求給專案 "B1"，狀態 "<目標狀態>"，原因 "<原因>"
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "reviewVersion"
    And 專案 "B1" 的狀態仍為 "PendingReview"
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

    Examples:
      | 目標狀態 | 原因       | 版本   |
      | Active   | 准予上線   | <省略> |
      | Rejected | 請補充說明 | <省略> |
      | Active   | 准予上線   |        |

  Scenario: 待審頁載入後專案已被核准並緊急停用，以舊版本核准應回傳 409 且仍為停用
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 專案 "B1" 經其他途徑變為 "Suspended"（含 Client 停用標記）
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "舊待審頁誤按核准"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    And 專案 "B1" 的狀態仍為 "Suspended"
    And 專案 "B1" 的 OAuth Client 已被標記為停用
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆

  Scenario: 取消停用不帶版本識別應回傳 200
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "Suspended"
    And 專案 "B1" 已建立對應狀態的 OAuth Client
    When 管理員 "Root" 送出未帶版本的狀態變更請求給專案 "B1"，狀態 "Active"，原因 "確認修復後恢復"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"

  Scenario: 帶舊版本進行緊急停用應回傳 200
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "Active"
    And 專案 "B1" 已建立對應狀態的 OAuth Client
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者修改專案 "B1" 的欄位 "purpose" 為 "停用前已被修改的用途"
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Suspended"，原因 "緊急斷路"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Suspended"

  Scenario Outline: 任何審核相關欄位異動後以舊版本核准皆應回傳 409
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立完整待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、Post-Logout URI "https://b1.example.com/logout"、範疇 "openid、profile"
    And 專案 "B1" 具有 "pending" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者修改專案 "B1" 的欄位 "<欄位>" 為 "<新值>"
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "准予上線"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"

    Examples:
      | 欄位                   | 新值                               |
      | name                   | 新應用名稱                         |
      | description            | 新應用簡介                         |
      | contactEmail           | updated-contact@example.com        |
      | logoUrl                | https://example.com/logo-v2.png    |
      | homepageUrl            | https://v2.example.com             |
      | organizationName       | 新測試團隊                         |
      | clientType             | Public                             |
      | redirectUris           | https://b1.example.com/cb-v2       |
      | postLogoutRedirectUris | https://b1.example.com/logout-v2   |
      | scopes                 | openid、email                      |
      | pendingFieldRequired   | false                              |
      | pendingFieldPurpose    | 更新後的暱稱使用目的               |

  Scenario: 相鄰字串欄位拼接邊界異動時以舊版本核准應回傳 409
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    When 開發者修改專案 "B1" 的欄位 "description" 為 "2測試"
    And 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者將專案 "B1" 的名稱改為 "B12" 且簡介改為 "測試"
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "准予上線"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"

  Scenario: 僅改變集合順序時版本應維持不變並核准成功
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立完整待審核 OAuth Client，Redirect URI "https://b1.example.com/cb1、https://b1.example.com/cb2"、Post-Logout URI "https://b1.example.com/logout"、範疇 "openid、profile"
    And 專案 "B1" 具有 "pending" 階段的欄位設定：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄送通知 |
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    When 開發者以相反順序重寫專案 "B1" 的 Redirect URI、Scope 與待審欄位
    And 管理員 "Root" 使用記錄的版本將專案 "B1" 的狀態改為 "Active"，原因 "准予上線"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"

  @stale-review-lock
  Scenario: 取得應用列鎖期間內容被修改提交後，以舊版本核准應回傳 409
    Given 平台上有應用專案 "B1"，擁有者 "Bob"，狀態 "PendingReview"
    And 專案 "B1" 已建立待審核 OAuth Client，Redirect URI "https://b1.example.com/cb"、範疇 "openid"
    When 管理員 "Root" 查看專案 "B1" 的詳情
    Then 回應狀態碼應為 200
    And 記錄詳情的版本識別
    Given 測試連線先鎖住專案 "B1" 並修改用途（尚未提交）
    When 管理員 "Root" 使用記錄的版本非同步送出將專案 "B1" 的狀態改為 "Active"，原因 "准予上線"
    And 等到核准請求進入等待應用鎖後提交測試交易
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/stale-review-version"
    And 專案 "B1" 的狀態仍為 "PendingReview"
    When 管理員 "Root" 查詢專案 "B1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
