Feature: 應用專案憑據與 OAuth 設定變更歷史（Activity Logs）
  身為開發者與平台稽核人員
  我希望所有憑據發行、作廢與 OAuth 設定變更都與操作在同一交易寫入不可篡改的稽核日誌，並可在開發者後台分頁查閱
  以便追蹤安全性變更、排除密鑰外洩風險，同時不洩漏管理員個人資訊與內部稽核動作

  Background:
    Given 初始化 Developer API 測試伺服器
    And 開發者 "Alice" 已建立專案 "Alice-App"
    And 專案 "Alice-App" 已通過管理員審核

  Scenario: 每一種憑據與 OAuth 設定變更各寫入一筆紀錄且摘要正確
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback、https://app.example.com/callback-2"、Post Logout URIs "https://app.example.com/logout"、範疇 "openid、profile、email"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 201
    When 開發者 "Alice" 作廢專案 "Alice-App" 的第 1 組 Secret
    Then 回應狀態碼應為 204
    When 開發者 "Alice" 為專案 "Alice-App" 建立 API Key，名稱 "計費服務"、環境 "Live"、範疇 "profile"、到期 ""
    Then 回應狀態碼應為 201
    When 開發者 "Alice" 撤銷專案 "Alice-App" 的第 1 把 API Key
    Then 回應狀態碼應為 204
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 5
    And 變更歷史應依序包含下列動作與操作者，且摘要包含關鍵字:
      | 動作                            | 操作者 | 摘要關鍵字 |
      | application.api_key_revoke      | 開發者 | 計費服務   |
      | application.api_key_issue       | 開發者 | 計費服務   |
      | application.secret_revoke       | 開發者 | cs_        |
      | application.secret_issue        | 開發者 | cs_        |
      | application.oauth_config_update | 開發者 | Client     |

  Scenario: OAuth 設定送出但內容完全沒有變更時不寫入變更歷史
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback"、Post Logout URIs ""、範疇 "openid、profile"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1

  Scenario: 變更失敗（驗證錯誤、409 衝突、無權限）不寫入變更歷史
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Public"、Redirect URIs "http://evil.example.com/cb"、Post Logout URIs ""、範疇 "openid"
    Then 回應狀態碼應為 400
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 409
    When 開發者 "Bob" 為專案 "Alice-App" 建立 API Key，名稱 "偷建"、環境 "Live"、範疇 "profile"、到期 ""
    Then 回應狀態碼應為 404
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 0

  Scenario Outline: 稽核寫入失敗時，憑據與設定變更一併取消
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 建立 API Key，範疇 "profile"，到期 ""
    And 資料庫暫時拒絕寫入專案 "Alice-App" 的稽核紀錄
    When 開發者 "Alice" 對專案 "Alice-App" 執行應失敗的變更 "<變更操作>"
    Then 回應狀態碼應為 503
    And 專案 "Alice-App" 的變更狀態應維持原狀 "<變更操作>"

    Examples:
      | 變更操作          |
      | 發行 Client Secret |
      | 作廢 Client Secret |
      | 發行 API Key      |
      | 撤銷 API Key      |
      | 更新 OAuth 設定   |

  Scenario: 變更歷史與資料庫稽核紀錄不含任何明文密鑰與雜湊
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 201
    When 開發者 "Alice" 為專案 "Alice-App" 建立 API Key，名稱 "安全檢查"、環境 "Live"、範疇 "profile"、到期 ""
    Then 回應狀態碼應為 201
    When 開發者 "Alice" 作廢專案 "Alice-App" 的第 1 組 Secret
    Then 回應狀態碼應為 204
    When 開發者 "Alice" 撤銷專案 "Alice-App" 的第 1 把 API Key
    Then 回應狀態碼應為 204
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史回應與資料庫稽核紀錄皆不應包含已發行憑據的明文與 SHA-256 雜湊

  Scenario: 管理員停用應用程式後開發者看得到停用紀錄，且不含管理員個資與 IP
    Given 資料庫已有管理員 "Admin-Root"（Email "root-secret@1111.com.tw"，IP "198.51.100.77"）停用專案 "Alice-App" 的稽核紀錄
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1
    And 變更歷史第 1 筆的動作應為 "application.suspend"、操作者應為 "平台管理員"
    And 變更歷史回應不應包含管理員 "Admin-Root" 的識別碼、Email 與 IP

  Scenario: 未公開的操作類型不出現在開發者變更歷史
    Given 資料庫已有專案 "Alice-App" 的內部稽核紀錄，動作依序為 "application.approve、application.reject、application.activate、application.field_change_approve"
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 0

  Scenario: 變更歷史依時間新到舊排序並支援分頁，他人或不存在的應用回傳 404
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 建立 API Key，範疇 "profile"，到期 ""
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 2 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 3，本頁應有 2 筆，第 1 筆動作為 "application.api_key_issue"
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 2 頁、每頁 2 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 3，本頁應有 1 筆，第 1 筆動作為 "application.oauth_config_update"
    When 開發者 "Bob" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 404
    When 開發者 "Alice" 查詢不存在的專案變更歷史
    Then 回應狀態碼應為 404

  Scenario: 管理後台可查到開發者的憑據變更紀錄
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    When 平台管理員查詢專案 "Alice-App" 的後台稽核紀錄
    Then 後台稽核紀錄應包含動作 "application.secret_issue" 與 "application.oauth_config_update"
