@field-consent-migration
Feature: 第三方會員資料欄位授權資料模型、Migration 與存量應用遷移
  身為維護授權平台與資料庫的工程師
  我希望建立第三方會員資料欄位授權的共用契約、資料表結構與存量應用遷移
  以便後續實作開發者後台逐欄申請、管理員審核與 OAuth 同意及資料過濾

  # #201；規格 docs/specs/third-party-member-field-consent.md §2、§3、§6。
  # 每個需要資料庫的情境使用獨立資料庫，避免與其他測試互相干擾。

  Scenario: 共用層定義完整的 7 個可申請會員資料欄位
    Then AuthShared.MemberConsentFields.All 應精確包含這 7 個可申請會員資料欄位代碼

  Scenario: 全新資料庫套用所有 DbContext 的 EF Core Migration 應順利完成並建立欄位授權結構、約束與 EF Core 讀寫驗證
    Given 一個全新的空白資料庫
    When 依序套用 IdentityApi、AuthServer、AdminApi 與 DeveloperApi 的最新 EF Core Migration
    Then 所有 DbContext 皆應無待套用之 Migration
    And 資料庫應存在資料表 "developer_application_field_consents" 且包含欄位 "id,application_id,stage,field,required,purpose,added_at"
    And 資料表 "developer_application_field_consents" 的欄位 "stage" 型別應為 "text"
    And 資料表 "developer_application_field_consents" 的欄位 "added_at" 型別應為 "timestamp with time zone"
    And 資料表 "developer_applications" 應包含待審欄位變更欄位 "field_change_status,field_change_review_comment"
    And 資料庫應存在資料表 "member_field_consents" 且包含欄位 "id,authorization_id,member_id,client_id,field,required,purpose,consented_at,revoked_at"
    And 資料表 "developer_application_field_consents" 應允許同一欄位同時存在 "approved" 與 "pending"，但同 stage 重複寫入時應觸發唯一約束錯誤
    And 資料表 "member_field_consents" 針對同一授權重複寫入相同欄位時應觸發唯一約束錯誤
    And 資料表 "developer_application_field_consents" 與 "member_field_consents" 應以 CHECK 約束拒絕非法 stage、非法 field 或空白 purpose
    And 應能透過 DeveloperApiDbContext、AdminApiDbContext 與 IdentityApiDbContext 正常讀寫欄位授權實體
    When 將 DeveloperApi 與 IdentityApi 回滾至欄位授權之前的 Migration 版本
    Then 資料表 "developer_application_field_consents" 與 "member_field_consents" 應已移除
    When 依序套用 IdentityApi、AuthServer、AdminApi 與 DeveloperApi 的最新 EF Core Migration
    Then 所有 DbContext 皆應無待套用之 Migration
    And 資料庫應存在資料表 "developer_application_field_consents" 且包含欄位 "id,application_id,stage,field,required,purpose,added_at"
    And 資料庫應存在資料表 "member_field_consents" 且包含欄位 "id,authorization_id,member_id,client_id,field,required,purpose,consented_at,revoked_at"

  Scenario: 既有已核准第三方應用程式遷移後僅保留原授權對應的 nickname 與 email，其餘 5 欄位不具授權
    Given 資料庫停在欄位授權功能之前的版本
    And 舊版資料庫已有下列應用程式與 OAuth Client
      | ClientId            | 專案狀態      | ConsentType | Scopes               | 寫入開發者專案 |
      | app-both            | Active        | explicit    | openid,profile,email | 是             |
      | app-profile-only    | Active        | explicit    | openid,profile       | 是             |
      | app-email-only      | Active        | explicit    | openid,email         | 是             |
      | app-openid-only     | Active        | explicit    | openid               | 是             |
      | app-empty-perms     | Active        | explicit    | __EMPTY__            | 是             |
      | app-pending         | PendingReview | explicit    | openid,profile,email | 是             |
      | app-rejected        | Rejected      | explicit    | openid,profile,email | 是             |
      | app-suspended       | Suspended     | explicit    | openid,profile,email | 是             |
      | app-first-party-dev | Active        | implicit    | openid,profile,email | 是             |
      | member-web-spa      | Active        | implicit    | openid,profile,email | 否             |
    When 依 DeveloperApi、AdminApi、AuthServer、IdentityApi 順序升級套用欄位授權功能的資料庫 Migration
    Then 應用程式 "app-both" 的生效中授權欄位應僅包含 "nickname,email"，皆為選填且具預設使用目的
    And 應用程式 "app-profile-only" 的生效中授權欄位應僅包含 "nickname"，皆為選填且具預設使用目的
    And 應用程式 "app-email-only" 的生效中授權欄位應僅包含 "email"，皆為選填且具預設使用目的
    And 應用程式 "app-openid-only" 的生效中授權欄位應為空
    And 應用程式 "app-empty-perms" 的生效中授權欄位應為空
    And 應用程式 "app-pending" 的生效中授權欄位應為空
    And 應用程式 "app-rejected" 的生效中授權欄位應為空
    And 應用程式 "app-suspended" 的生效中授權欄位應為空
    And 應用程式 "app-first-party-dev" 的生效中授權欄位應為空
    And 應用程式 "member-web-spa" 的生效中授權欄位應為空
    And 上述所有應用程式皆不應具有 "birthday,education,job_title,address,phone_number" 的授權欄位

  Scenario: 既有會員的永久授權紀錄遷移後同步對齊僅保留已同意的 nickname 與 email
    Given 資料庫停在欄位授權功能之前的版本
    And 舊版資料庫已有會員 "m1@1111.com.tw"
    And 舊版資料庫已有下列應用程式與 OAuth Client
      | ClientId              | 專案狀態      | ConsentType | Scopes               | 寫入開發者專案 |
      | app-both              | Active        | explicit    | openid,profile,email | 是             |
      | app-partial           | Active        | explicit    | openid,profile,email | 是             |
      | app-explicit-adhoc    | Active        | explicit    | openid,profile,email | 是             |
      | app-revoked           | Active        | explicit    | openid,profile,email | 是             |
      | app-pending-auth      | PendingReview | explicit    | openid,profile,email | 是             |
      | demo-third-party-app  | Active        | explicit    | openid,profile,email | 否             |
      | app-empty-scopes      | Active        | explicit    | openid,profile,email | 是             |
      | member-web-spa        | Active        | implicit    | openid,profile,email | 否             |
    And 會員 "m1@1111.com.tw" 在舊版資料庫已有下列 OAuth 授權紀錄
      | ClientId             | Type      | Status  | Scopes               |
      | app-both             | permanent | valid   | openid,profile,email |
      | app-partial          | permanent | valid   | openid,profile       |
      | app-explicit-adhoc   | adhoc     | valid   | openid,profile,email |
      | app-revoked          | permanent | revoked | openid,profile,email |
      | app-pending-auth     | permanent | valid   | openid,profile,email |
      | demo-third-party-app | permanent | valid   | openid,profile,email |
      | app-empty-scopes     | permanent | valid   | __WHITESPACE__       |
      | member-web-spa       | permanent | valid   | openid,profile,email |
    When 升級套用欄位授權功能的資料庫 Migration
    Then 會員 "m1@1111.com.tw" 對應用程式 "app-both" 應有生效中的同意欄位 "nickname,email"，且皆為選填、具預設使用目的並對應原授權編號
    And 會員 "m1@1111.com.tw" 對應用程式 "app-partial" 應有生效中的同意欄位 "nickname"，且皆為選填、具預設使用目的並對應原授權編號
    And 會員 "m1@1111.com.tw" 對應用程式 "app-explicit-adhoc" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "app-revoked" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "app-pending-auth" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "demo-third-party-app" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "app-empty-scopes" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "member-web-spa" 的同意欄位應為空
    When 再次執行所有 DbContext 的 Migration
    Then 會員 "m1@1111.com.tw" 對應用程式 "app-both" 的同意欄位筆數仍應為 2
    And 應用程式 "app-both" 的生效中授權欄位筆數仍應為 2

  Scenario: 單獨執行 DeveloperApi Migration 且其他服務資料表不存在時仍可順利升級
    Given 一個全新的空白資料庫
    When 單獨套用 DeveloperApi 的最新 EF Core Migration
    Then 資料庫應存在資料表 "developer_application_field_consents" 且包含欄位 "id,application_id,stage,field,required,purpose,added_at"
    And 資料表 "developer_applications" 應包含待審欄位變更欄位 "field_change_status,field_change_review_comment"

  Scenario: 既有欄位授權資料升級至 added_at Migration 後為 null 且回滾 Down 可移除該欄位
    Given 資料庫停在 "20261227120000_AddApplicationFieldConsents" 版本且已有生效中欄位設定
    When 單獨套用 DeveloperApi 的最新 EF Core Migration
    Then 所有 DbContext 中 DeveloperApi 應無待套用之 Migration
    And 既有生效中欄位設定的 added_at 皆應為 null
    When 將 DeveloperApi 回滾至 "20261227120000_AddApplicationFieldConsents" 版本
    Then 資料表 "developer_application_field_consents" 不應包含欄位 "added_at"
    When 單獨套用 DeveloperApi 的最新 EF Core Migration
    Then 資料表 "developer_application_field_consents" 應包含欄位 "added_at"

  Scenario: 單獨執行 IdentityApi Migration 且其他服務資料表不存在時仍可順利升級
    Given 一個全新的空白資料庫
    When 單獨套用 IdentityApi 的最新 EF Core Migration
    Then 資料庫應存在資料表 "member_field_consents" 且包含欄位 "id,authorization_id,member_id,client_id,field,required,purpose,consented_at,revoked_at"
