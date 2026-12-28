Feature: 應用專案送審與 OAuth 設定須同一交易寫入
  身為開發者
  我希望建立、重新送審或修改應用專案時，應用專案與 OAuth Client 設定能同一交易寫入
  以便在第二步寫入失敗時不會留下不一致的狀態或卡在待審核

  Background:
    Given 初始化可模擬 OAuth Client 資料庫錯誤的測試伺服器

  Scenario Outline: 建立應用專案時 OAuth 設定寫入失敗不應留下應用專案
    Given 寫入 OAuth Client 時資料庫會在 "<時機>" 失敗
    When 開發者 "Alice" 送出完整申請單，名稱 "失敗的應用-<時機>"、簡介 "測試用"、聯絡 Email "dev@example.com"、用途 "提供會員快速登入服務"、團隊 "甲骨文團隊"、Client 類型 "Confidential"、Redirect URIs "https://app.example.com/callback"、範疇 "openid、profile"
    Then 回應狀態碼應為 500
    And 模擬的 OAuth Client 資料庫錯誤應已發生
    And 開發者 "Alice" 的專案清單應為 ""
    And 不應存在顯示名稱為 "失敗的應用-<時機>" 的 OAuth Client

    Examples:
      | 時機   |
      | 寫入後 |
      | 提交時 |

  Scenario Outline: 重新送審時 OAuth 設定寫入失敗應維持退件狀態與原內容且可再次重送
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    And 寫入 OAuth Client 時資料庫會在 "<時機>" 失敗
    When 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 "Alice 修正版"、用途 "已補充完整服務流程與隱私用途" 並重新送出審核
    Then 回應狀態碼應為 500
    And 模擬的 OAuth Client 資料庫錯誤應已發生
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice-1"
    And 回應的專案簡介應為 "測試用簡介"
    And 回應的專案用途應為 "串接平台單一登入服務"
    And 回應的專案狀態應為 "Rejected"
    And 回應的審核意見應為 "用途說明不足"
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應狀態碼應為 200
    And 回應的客戶端類型應為 "Public"
    And 回應的 Redirect URIs 應為 "https://app.example.com/callback"
    And 回應的範疇應為 "openid、profile"
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice-1"
    When 開發者 "Alice" 查詢專案 "Alice-1" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1
    When 解除模擬的 OAuth Client 資料庫錯誤
    And 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 "Alice 修正版"、用途 "已補充完整服務流程與隱私用途" 並重新送出審核
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "PendingReview"
    And 回應的專案名稱應為 "Alice 修正版"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "PendingReview"
    And 回應的專案名稱應為 "Alice 修正版"
    When 開發者 "Alice" 取得專案 "Alice-1" 的 OAuth 設定
    Then 回應狀態碼應為 200
    And 回應的客戶端類型應為 "Confidential"
    And 回應的 Redirect URIs 應為 "https://app.example.com/v2/callback"
    And 回應的範疇應為 "openid、profile、email"

    Examples:
      | 時機   |
      | 寫入後 |
      | 提交時 |

  Scenario Outline: 修改應用專案名稱時 Client 名稱更新失敗應維持原內容不變
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    And 寫入 OAuth Client 時資料庫會在 "<時機>" 失敗
    When 開發者 "Alice" 將專案 "Alice-1" 更新為名稱 "Alice 改名"
    Then 回應狀態碼應為 500
    And 模擬的 OAuth Client 資料庫錯誤應已發生
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice-1"
    And 回應的專案簡介應為 "測試用簡介"
    And 回應的專案用途應為 "串接平台單一登入服務"
    And Auth Server 中專案 "Alice-1" 的 Client 顯示名稱應為 "Alice-1"

    Examples:
      | 時機   |
      | 寫入後 |
      | 提交時 |
