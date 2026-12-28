Feature: 應用專案申請單管理與 Application Ownership 資料隔離
  身為以統一會員帳號登入的開發者
  我希望送出完整的應用程式申請單並在核准後管理專案，退件時可修改後重新送審
  以便安全串接統一身分與授權平台，且他人無法檢視或修改我的專案

  Background:
    Given 初始化 Developer API 測試伺服器

  Scenario: 開發者送出單一申請單時建立專案與 OAuth Client 且狀態為待審核
    When 開發者 "Alice" 送出完整申請單，名稱 "我的應用"、簡介 "測試用"、聯絡 Email "dev@example.com"、用途 "提供會員快速登入服務"、團隊 "甲骨文團隊"、Client 類型 "Confidential"、Redirect URIs "https://app.example.com/callback"、範疇 "openid、profile"
    Then 回應狀態碼應為 201
    And 回應的專案名稱應為 "我的應用"
    And 回應的專案用途應為 "提供會員快速登入服務"
    And 回應的專案團隊應為 "甲骨文團隊"
    And 回應的專案應有系統產生的 clientId
    And 回應的專案狀態應為 "PendingReview"
    And Auth Server 中該新專案的 Client 應標記為待審核
    And 開發者 "Alice" 的專案清單應為 "我的應用"

  Scenario: 建立應用專案時可附上 Logo 與官網
    When 開發者 "Alice" 建立應用專案，名稱 "我的應用"、簡介 "測試用"、聯絡 Email "dev@example.com"，Logo "https://cdn.example.com/logo.png"、官網 "https://app.example.com"
    Then 回應狀態碼應為 201
    And 回應的專案 Logo 應為 "https://cdn.example.com/logo.png"
    And 回應的專案官網應為 "https://app.example.com"

  Scenario Outline: 申請單欄位驗證失敗時拒絕建立
    When 開發者 "Alice" 送出完整申請單，名稱 "<名稱>"、簡介 "<簡介>"、聯絡 Email "<Email>"、用途 "<用途>"、團隊 ""、Client 類型 "Public"、Redirect URIs "<RedirectUris>"、範疇 "<範疇>"
    Then 回應狀態碼應為 400
    And 回應的錯誤應指出欄位 "<欄位>"
    And 開發者 "Alice" 的專案清單應為 ""

    Examples:
      | 名稱 | 簡介 | Email           | 用途   | RedirectUris                     | 範疇          | 欄位                       |
      |      | 簡介 | dev@example.com | 業務   | https://app.example.com/callback | openid        | name                       |
      | 名稱 |      | dev@example.com | 業務   | https://app.example.com/callback | openid        | description                |
      | 名稱 | 簡介 | not-an-email    | 業務   | https://app.example.com/callback | openid        | contactEmail               |
      | 名稱 | 簡介 | dev@example.com |        | https://app.example.com/callback | openid        | purpose                    |
      | 名稱 | 簡介 | dev@example.com | 業務   |                                  | openid        | oauthClient.redirectUris   |
      | 名稱 | 簡介 | dev@example.com | 業務   | http://localhost:3000/callback   | openid        | oauthClient.redirectUris   |
      | 名稱 | 簡介 | dev@example.com | 業務   | https://app.example.com/callback | developer_api | oauthClient.scopes         |

  Scenario: 專案清單只包含自己建立的專案
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 開發者 "Alice" 已建立專案 "Alice-2"
    And 開發者 "Bob" 已建立專案 "Bob-1"
    Then 開發者 "Alice" 的專案清單應為 "Alice-2、Alice-1"
    And 開發者 "Bob" 的專案清單應為 "Bob-1"

  Scenario: 待審核中的專案鎖定無法修改基本資料與 OAuth 設定
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    When 開發者 "Alice" 將專案 "Alice-1" 更新為名稱 "審核中偷改"
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "申請單審核中，鎖定無法修改。"
    When 開發者 "Alice" 設定專案 "Alice-1" 的 OAuth Client：類型 "Public"、Redirect URIs "https://evil.example.com/cb"、Post Logout URIs ""、範疇 "openid"
    Then 回應狀態碼應為 409

  Scenario: 核准後的專案可檢視並更新基本資料
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    When 開發者 "Alice" 將專案 "Alice-1" 更新為名稱 "Alice 改名"
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice 改名"
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice 改名"

  Scenario: 被退件的專案可修改後重新送出審核並回到待審核狀態
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已被管理員退件，原因 "用途說明不足"
    When 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 "Alice 修正版"、用途 "已補充完整服務流程與隱私用途" 並重新送出審核
    Then 回應狀態碼應為 200
    And 回應的專案名稱應為 "Alice 修正版"
    And 回應的專案用途應為 "已補充完整服務流程與隱私用途"
    And 回應的專案狀態應為 "PendingReview"
    And Auth Server 中該新專案的 Client 應標記為待審核

  Scenario: 非退件狀態的專案不可呼叫重新送審端點
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    When 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 "重送"、用途 "重送" 並重新送出審核
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "只有已退件的申請單才能重新送出審核。"

  Scenario: 開發者無法檢視他人的專案
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    When 開發者 "Bob" 檢視專案 "Alice-1"
    Then 回應狀態碼應為 404
    And 回應應為 Problem Details

  Scenario: 開發者無法修改他人的專案
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    When 開發者 "Bob" 將專案 "Alice-1" 更新為名稱 "被入侵"
    Then 回應狀態碼應為 404
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice-1"

  Scenario Outline: 無效的 Access Token 無法存取專案清單
    When 以 <Token 情況> 取得專案清單
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details

    Examples:
      | Token 情況                          | 狀態碼 |
      | 未帶 Access Token                   | 401    |
      | 偽造的 Access Token                 | 401    |
      | 已過期的 Access Token               | 401    |
      | 使用未知金鑰簽署的 Access Token     | 401    |
      | 缺少 developer_api 範疇的 Access Token | 403 |
      | sub 不是有效會員識別碼的 Access Token | 403 |

  Scenario: 修改內容驗證失敗時回傳 400 且不套用
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    When 開發者 "Alice" 將專案 "Alice-1" 更新為名稱 ""
    Then 回應狀態碼應為 400
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice-1"

  Scenario: 重新送審驗證失敗回傳 400，他人重新送審回傳 404
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 專案 "Alice-1" 已通過管理員審核
    Given 專案 "Alice-1" 已被管理員退件，原因 "用途不明"
    When 開發者 "Alice" 將專案 "Alice-1" 修改為名稱 ""、用途 "補充用途" 並重新送出審核
    Then 回應狀態碼應為 400
    When 開發者 "Bob" 將專案 "Alice-1" 修改為名稱 "搶走"、用途 "補充用途" 並重新送出審核
    Then 回應狀態碼應為 404
    And 開發者 "Alice" 檢視專案 "Alice-1" 的名稱應為 "Alice-1"
    When 開發者 "Alice" 檢視專案 "Alice-1"
    Then 回應的專案狀態應為 "Rejected"

  Scenario: 選填網址傳空字串視為未填，未申請欄位時回傳空陣列
    When 開發者 "Alice" 以空字串的 Logo、官網與團隊建立專案 "空白選填"
    Then 回應狀態碼應為 201
    And 回應的 logoUrl、homepageUrl、organizationName 應為 null
    And 回應的生效中欄位應有 0 筆
    And 回應的待審欄位應有 0 筆

  Scenario: 未預期的錯誤回傳 500 Problem Details 且不洩漏例外細節
    Given 讀取應用專案時發生未預期的錯誤
    When 開發者 "Alice" 取得自己的專案清單
    Then 回應狀態碼應為 500
    And 回應應為 Problem Details
    And 回應內容不應含有例外訊息與例外型別
