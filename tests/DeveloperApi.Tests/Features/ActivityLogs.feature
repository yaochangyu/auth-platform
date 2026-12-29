@activity_logs
Feature: 應用專案憑據與 OAuth 設定變更歷史（Activity Logs）
  身為開發者與平台稽核人員
  我希望所有憑據發行、作廢與 OAuth 設定變更都與操作在同一交易寫入不可篡改的稽核日誌，並可在開發者後台分頁查閱
  以便追蹤安全性變更、排除密鑰外洩風險，同時不洩漏管理員個人資訊與內部稽核動作

  Background:
    Given 初始化 Developer API 測試伺服器
    And 開發者 "Alice" 已建立專案 "Alice-App"
    And 專案 "Alice-App" 已通過管理員審核

  Scenario: 建立專案後即有初始 OAuth 設定紀錄，且 before_json 為 null
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1
    And 變更歷史應依序包含下列動作與操作者，且摘要為:
      | 動作                            | 操作者 | 摘要        |
      | application.oauth_config_update | 開發者 | 建立初始 OAuth 設定 |
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 before_json 應為 null

  Scenario: 每一種憑據與 OAuth 設定變更各寫入一筆紀錄且摘要與前後值正確
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback、https://app.example.com/callback-2"、Post Logout URIs "https://app.example.com/logout"、範疇 "openid、profile、email"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 201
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
    And 變更歷史總筆數應為 7
    And 變更歷史應依序包含下列動作與操作者，且摘要為:
      | 動作                            | 操作者 | 摘要              |
      | application.api_key_revoke      | 開發者 | 撤銷 API Key（前綴 {第1把Key前綴}） |
      | application.api_key_issue       | 開發者 | 發行 Live API Key（前綴 {第1把Key前綴}） |
      | application.secret_revoke       | 開發者 | 作廢 Client Secret（前綴 {第1組Secret前綴}） |
      | application.secret_issue        | 開發者 | 發行 Client Secret（前綴 {第2組Secret前綴}） |
      | application.secret_issue        | 開發者 | 發行 Client Secret（前綴 {第1組Secret前綴}） |
      | application.oauth_config_update | 開發者 | Client 類型由 Public 改為 Confidential、新增 1 筆 Redirect URI、新增 1 筆 Post-Logout Redirect URI、新增範疇 email |
      | application.oauth_config_update | 開發者 | 建立初始 OAuth 設定     |
    And 變更歷史回應不應包含 "https://app.example.com/callback-2"
    And 變更歷史回應與資料庫稽核紀錄皆不應包含 "計費服務"
    And 資料庫中專案 "Alice-App" 最新一筆 "application.oauth_config_update" 稽核紀錄的前後值應為:
      | 欄位                   | 變更前                           | 變更後                                                                    |
      | clientType             | Public                           | Confidential                                                              |
      | redirectUris           | https://app.example.com/callback | https://app.example.com/callback、https://app.example.com/callback-2      |
      | postLogoutRedirectUris |                                  | https://app.example.com/logout                                            |
      | scopes                 | openid、profile                  | email、openid、profile                                                    |

  Scenario: 退件後重新送審，僅 OAuth 設定有變才寫入歷史
    Given 專案 "Alice-App" 已被管理員退件，原因 "用途說明不足"
    When 開發者 "Alice" 將專案 "Alice-App" 修改為名稱 "Alice 修正版"、用途 "補充用途" 並重新送審，OAuth 設定不變
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1
    Given 專案 "Alice-App" 已被管理員退件，原因 "需改回調網址"
    When 開發者 "Alice" 將專案 "Alice-App" 修改為名稱 "Alice 再修版"、用途 "再補用途" 並重新送出審核
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 2
    And 變更歷史第 1 筆的動作應為 "application.oauth_config_update"、操作者應為 "開發者"

  Scenario: 改名、OAuth 設定內容相同或僅順序不同時，不寫入變更歷史
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 將專案 "Alice-App" 更新為名稱 "Alice-App 新名稱"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback"、Post Logout URIs ""、範疇 "profile、openid"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback、https://app.example.com/callback-2"、Post Logout URIs ""、範疇 "openid、profile"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://app.example.com/callback-2、https://app.example.com/callback"、Post Logout URIs ""、範疇 "profile、openid"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 3

  Scenario: 等價網址重複送出只記錄一次，且稽核內容只含實際保存的網址
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://a.example.com、https://a.example.com/"、Post Logout URIs "https://b.example.com、https://b.example.com/"、範疇 "openid、profile"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://a.example.com、https://a.example.com/"、Post Logout URIs "https://b.example.com、https://b.example.com/"、範疇 "openid、profile"
    Then 回應狀態碼應為 200
    And 專案 "Alice-App" 的 "application.oauth_config_update" 稽核紀錄恰有 3 筆
    And 專案 "Alice-App" 最新一筆稽核紀錄的網址應與 OAuth Client 實際保存的一致

  Scenario: 變更歷史讀取失敗時回傳 503，且不說成變更未套用
    Given 讀取稽核紀錄暫時失敗
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 503
    And 回應應為 Problem Details
    And 回應的 Problem Details 應包含有效的 traceId
    And Problem Details 的標題應為 "變更歷史暫時無法讀取，請稍後再試"

  Scenario: Confidential 改為 Public 清除全部有效 Secret 時，寫入一筆含 clearedSecrets 的設定變更紀錄
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Public"、Redirect URIs "https://app.example.com/callback"、Post Logout URIs ""、範疇 "openid、profile"
    Then 回應狀態碼應為 200
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 5
    And 變更歷史第 1 筆的動作應為 "application.oauth_config_update"、操作者應為 "開發者"
    And 變更歷史第 1 筆的摘要應為 "Client 類型由 Confidential 改為 Public、清除 2 組 Client Secret"
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 details_json 應包含 clearedSecrets 為 2

  Scenario: 變更失敗（驗證錯誤、409 衝突、無權限）不寫入變更歷史
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Public"、Redirect URIs "http://evil.example.com/cb"、Post Logout URIs ""、範疇 "openid"
    Then 回應狀態碼應為 400
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 409
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    When 開發者 "Alice" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 409
    When 開發者 "Alice" 為專案 "Alice-App" 建立失敗的 API Key（空名稱）
    Then 回應狀態碼應為 400
    When 開發者 "Bob" 為專案 "Alice-App" 建立 API Key，名稱 "偷建"、環境 "Live"、範疇 "profile"、到期 ""
    Then 回應狀態碼應為 404
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 4

  Scenario Outline: 稽核寫入失敗時，憑據與設定變更一併取消並回傳 503
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 建立 API Key，範疇 "profile"，到期 ""
    And 專案 "Alice-App" 視操作準備退件狀態 "<變更操作>"
    And 資料庫暫時拒絕寫入開發者 "Alice" 的稽核紀錄
    When 開發者 "Alice" 對專案 "Alice-App" 執行應失敗的變更 "<變更操作>"
    Then 回應狀態碼應為 503
    And 回應應為 Problem Details
    And 回應的 Problem Details 應包含有效的 traceId
    And Problem Details 的類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 回應內容不應包含任何憑據前綴明文
    And 專案 "Alice-App" 的變更狀態應維持原狀 "<變更操作>"

    Examples:
      | 變更操作          |
      | 建立專案          |
      | 重新送審          |
      | 發行 Client Secret |
      | 作廢 Client Secret |
      | 發行 API Key      |
      | 撤銷 API Key      |
      | 更新 OAuth 設定   |

  Scenario: 並行重複撤銷 API Key 或 Client Secret 只會成功一次並只寫一筆稽核紀錄
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 建立 API Key，範疇 "profile"，到期 ""
    When 外部交易鎖住專案 "Alice-App" 的第 1 把 API Key 後，開發者 "Alice" 同時送出兩次撤銷 API Key
    Then 兩次撤銷 API Key 應為一個 204 與一個 404，且專案 "Alice-App" 的 "application.api_key_revoke" 稽核紀錄恰有 1 筆
    When 開發者 "Alice" 再次撤銷專案 "Alice-App" 的第 1 把 API Key
    Then 回應狀態碼應為 404
    And 專案 "Alice-App" 的 "application.api_key_revoke" 稽核紀錄恰有 1 筆
    When 外部交易鎖住專案 "Alice-App" 的 OAuth Client 後，開發者 "Alice" 同時送出兩次作廢第 1 組 Secret
    Then 兩次作廢 Secret 應為一個 204 與一個 404 或 409，且專案 "Alice-App" 的 "application.secret_revoke" 稽核紀錄恰有 1 筆
    When 開發者 "Alice" 再次作廢專案 "Alice-App" 的第 1 組 Secret
    Then 回應狀態碼應為 404
    And 專案 "Alice-App" 的 "application.secret_revoke" 稽核紀錄恰有 1 筆

  Scenario: 變更歷史與資料庫稽核紀錄不含任何明文密鑰、雜湊與保護密文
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
    And 變更歷史回應與資料庫稽核紀錄皆不應包含已發行憑據的明文、雜湊與保護密文

  Scenario Outline: 停用應用程式（管理員直停與會員停權連帶）後開發者看得到停用紀錄，且不含個資與停用原因
    Given 資料庫已有 "<停用來源>"（管理員 "Admin-Root"，Email "root-secret@1111.com.tw"，IP "198.51.100.77"，原因 "內部調查：王小明 0912-345-678 檢舉"）停用專案 "Alice-App" 的稽核紀錄
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 2
    And 變更歷史第 1 筆的動作應為 "application.suspend"、操作者應為 "平台管理員"
    And 變更歷史第 1 筆的摘要應依序包含數字 "2"、"5"、"8"
    And 變更歷史回應不應包含管理員 "Admin-Root" 的識別碼、Email、IP 與停用原因 "內部調查：王小明 0912-345-678 檢舉"

    Examples:
      | 停用來源         |
      | 管理員直接停用   |
      | 會員停權連帶停用 |

  Scenario: 應用處於不同狀態時皆可查詢變更歷史
    Given 開發者 "Alice" 已建立狀態為 "<狀態>" 的專案 "State-App"
    When 開發者 "Alice" 查詢專案 "State-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1

  Examples:
    | 狀態          |
    | Active        |
    | PendingReview |
    | Rejected      |
    | Suspended     |

  Scenario: 未公開的操作類型不出現在開發者變更歷史
    Given 資料庫已有專案 "Alice-App" 的內部稽核紀錄，動作依序為 "application.approve、application.reject、application.activate、application.field_change_approve"
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 1

  Scenario: 變更歷史依時間新到舊排序、支援分頁與邊界夾取，並隔離他人或同擁有者其他應用
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    And 開發者 "Alice" 已為專案 "Alice-App" 建立 API Key，範疇 "profile"，到期 ""
    And 資料庫插入一筆時間早於上述操作的 "application.suspend" 稽核紀錄於專案 "Alice-App"
    And 開發者 "Alice" 已建立專案 "Alice-App-B"
    And 專案 "Alice-App-B" 已通過管理員審核
    And 開發者 "Alice" 已將專案 "Alice-App-B" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App-B" 產生 Client Secret
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史（不帶分頁參數）
    Then 回應狀態碼應為 200
    And 回應頁碼應為 1、每頁筆數應為 20、總筆數應為 5
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 2 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 5，本頁應有 2 筆，第 1 筆動作為 "application.api_key_issue"
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 3 頁、每頁 2 筆
    Then 回應狀態碼應為 200
    And 變更歷史總筆數應為 5，本頁應有 1 筆，第 1 筆動作為 "application.suspend"
    When 開發者 "Bob" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 回應狀態碼應為 404
    When 開發者 "Alice" 查詢不存在的專案變更歷史
    Then 回應狀態碼應為 404

  Scenario Outline: 分頁參數超出範圍時自動夾到邊界並回傳 200
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 <page> 頁、每頁 <pageSize> 筆
    Then 回應狀態碼應為 200
    And 回應頁碼應為 <expectedPage>、每頁筆數應為 <expectedPageSize>、本頁應有 <expectedCount> 筆、總筆數應為 2

    Examples:
      | page       | pageSize | expectedPage | expectedPageSize | expectedCount |
      | 0          | 20       | 1            | 20               | 2             |
      | -1         | 0        | 1            | 1                | 1             |
      | 1          | 101      | 1            | 100              | 2             |
      | 2147483647 | 50       | 2147483647   | 50               | 0             |
      | 134217729  | 32       | 134217729    | 32               | 0             |

  Scenario: 查詢變更歷史的存取控制（401 與 403）
    When 未帶 Token 查詢專案 "Alice-App" 的變更歷史
    Then 回應狀態碼應為 401
    When 開發者 "Alice" 以缺少 "developer_api" 範疇的 Token 查詢專案 "Alice-App" 的變更歷史
    Then 回應狀態碼應為 403

  Scenario: client_ip 只採信受信任反向代理轉送的 X-Forwarded-For
    When 開發者 "Alice" 透過受信任代理轉送 IP "198.51.100.7" 將專案 "Alice-App" 設為 Confidential Client
    Then 回應狀態碼應為 200
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 client_ip 應為 "198.51.100.7"
    When 開發者 "Alice" 從不受信任來源 "198.51.100.99" 偽造轉送 IP "203.0.113.55" 為專案 "Alice-App" 產生 Client Secret
    Then 回應狀態碼應為 201
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 client_ip 應為 "198.51.100.99"
    When 開發者 "Alice" 透過受信任代理轉送 IP "::ffff:198.51.100.8" 將專案 "Alice-App" 設為 Confidential Client，範疇 "openid"
    Then 回應狀態碼應為 200
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 client_ip 應為 "198.51.100.8"

  Scenario: client_ip 採信受信任網段內代理轉送的 X-Forwarded-For
    Given 測試伺服器改以信任網段 "198.18.0.0/24" 重新啟動
    And 開發者 "Alice" 已建立專案 "Net-App"
    And 專案 "Net-App" 已通過管理員審核
    And 開發者 "Alice" 已將專案 "Net-App" 設為 Confidential Client
    When 開發者 "Alice" 從受信任網段內的代理 "198.18.0.5" 轉送 IP "203.0.113.77" 為專案 "Net-App" 產生 Client Secret
    Then 回應狀態碼應為 201
    And 資料庫中專案 "Net-App" 最新一筆稽核紀錄的 client_ip 應為 "203.0.113.77"

  Scenario: 取不到來源位址時稽核紀錄的 client_ip 記為 unknown
    Given 連線沒有來源位址
    And 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    Then 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 client_ip 應為 "unknown"

  Scenario: OAuth 設定變更摘要完整列出每一項差異，且沒有清除 Secret 時不記 details
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    When 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 變更歷史第 1 筆的摘要應為 "Client 類型由 Public 改為 Confidential"
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://b.example.com/cb、https://c.example.com/cb"、Post Logout URIs "https://app.example.com/out"、範疇 "openid、offline_access、email"
    And 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 變更歷史第 1 筆的摘要應為 "新增 2 筆 Redirect URI、移除 1 筆 Redirect URI、新增 1 筆 Post-Logout Redirect URI、新增範疇 email、offline_access、移除範疇 profile"
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Confidential"、Redirect URIs "https://b.example.com/cb"、Post Logout URIs ""、範疇 "openid"
    And 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 變更歷史第 1 筆的摘要應為 "移除 1 筆 Redirect URI、移除 1 筆 Post-Logout Redirect URI、移除範疇 email、offline_access"
    When 開發者 "Alice" 設定專案 "Alice-App" 的 OAuth Client：類型 "Public"、Redirect URIs "https://b.example.com/cb"、Post Logout URIs ""、範疇 "openid"
    And 開發者 "Alice" 查詢專案 "Alice-App" 的變更歷史，第 1 頁、每頁 20 筆
    Then 變更歷史第 1 筆的摘要應為 "Client 類型由 Confidential 改為 Public"
    And 資料庫中專案 "Alice-App" 最新一筆稽核紀錄的 details_json 應不含 clearedSecrets

  Scenario: 資料庫 audit_logs 欄位符合管理後台查詢規格
    Given 開發者 "Alice" 已將專案 "Alice-App" 設為 Confidential Client
    And 開發者 "Alice" 已為專案 "Alice-App" 產生 Client Secret
    Then AdminApiDbContext 的 AuditLogs 應包含專案 "Alice-App" 由開發者 "Alice" 執行的 "application.secret_issue" 與 "application.oauth_config_update" 紀錄
    And AdminApiDbContext 中 Secret 發行紀錄的前後值只含實際的 secretId 與前綴，OAuth 設定紀錄的 clientType 由 "Public" 改為 "Confidential"
