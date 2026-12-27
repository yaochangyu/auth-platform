@field-consent-migration
Feature: 第三方會員資料欄位授權資料模型、Migration 與存量應用遷移
  身為維護授權平台與資料庫的工程師
  我希望建立第三方會員資料欄位授權的共用契約、資料表結構與存量應用遷移
  以便後續實作開發者後台逐欄申請、管理員審核與 OAuth 同意及資料過濾

  # #201；規格 docs/specs/third-party-member-field-consent.md §2、§3、§6。
  # 每個需要資料庫的情境使用獨立資料庫，避免與其他測試互相干擾。

  Scenario: 共用層定義完整的 7 個可申請會員資料欄位
    Then AuthShared 應定義完整的 7 個可申請會員資料欄位代碼

  Scenario: 全新資料庫套用所有 DbContext 的 EF Core Migration 應順利完成並建立欄位授權結構
    Given 一個全新的空白資料庫
    When 依序套用 IdentityApi、AuthServer、AdminApi 與 DeveloperApi 的最新 EF Core Migration
    Then 所有 DbContext 皆應無待套用之 Migration
    And 資料庫應存在資料表 "developer_application_field_consents" 且包含欄位 "id,application_id,stage,field,required,purpose"
    And 資料表 "developer_applications" 應包含待審欄位變更欄位 "field_change_status,field_change_review_comment"
    And 資料庫應存在資料表 "member_field_consents" 且包含欄位 "id,authorization_id,member_id,client_id,field,required,purpose,consented_at,revoked_at"

  Scenario: 既有已核准第三方應用程式遷移後僅保留原授權對應的 nickname 與 email，其餘 5 欄位不具授權
    Given 資料庫停在欄位授權功能之前的版本
    And 舊版資料庫已有下列應用程式與 OAuth Client
      | ClientId         | 專案狀態      | ConsentType | Scopes                 |
      | app-both         | Active        | explicit    | openid,profile,email   |
      | app-profile-only | Active        | explicit    | openid,profile         |
      | app-email-only   | Active        | explicit    | openid,email           |
      | app-openid-only  | Active        | explicit    | openid                 |
      | app-pending      | PendingReview | explicit    | openid,profile,email   |
      | member-web-spa   | Active        | implicit    | openid,profile,email   |
    When 升級套用欄位授權功能的資料庫 Migration
    Then 應用程式 "app-both" 的生效中授權欄位應僅包含 "nickname,email"，皆為選填且具預設使用目的
    And 應用程式 "app-profile-only" 的生效中授權欄位應僅包含 "nickname"，皆為選填且具預設使用目的
    And 應用程式 "app-email-only" 的生效中授權欄位應僅包含 "email"，皆為選填且具預設使用目的
    And 應用程式 "app-openid-only" 的生效中授權欄位應為空
    And 應用程式 "app-pending" 的生效中授權欄位應為空
    And 應用程式 "member-web-spa" 的生效中授權欄位應為空
    And 上述所有應用程式皆不應具有 "birthday,education,job_title,address,phone_number" 的授權欄位

  Scenario: 既有會員的永久授權紀錄遷移後同步對齊僅保留已同意的 nickname 與 email
    Given 資料庫停在欄位授權功能之前的版本
    And 舊版資料庫已有會員 "m1@1111.com.tw"
    And 舊版資料庫已有下列應用程式與 OAuth Client
      | ClientId         | 專案狀態 | ConsentType | Scopes               |
      | app-both         | Active   | explicit    | openid,profile,email |
      | app-profile-only | Active   | explicit    | openid,profile       |
      | app-revoked      | Active   | explicit    | openid,profile,email |
      | member-web-spa   | Active   | implicit    | openid,profile,email |
    And 會員 "m1@1111.com.tw" 在舊版資料庫已有下列 OAuth 授權紀錄
      | ClientId         | Type      | Status  | Scopes               |
      | app-both         | permanent | valid   | openid,profile,email |
      | app-profile-only | permanent | valid   | openid,profile       |
      | app-revoked      | permanent | revoked | openid,profile,email |
      | member-web-spa   | adhoc     | valid   | openid,profile,email |
    When 升級套用欄位授權功能的資料庫 Migration
    Then 會員 "m1@1111.com.tw" 對應用程式 "app-both" 應有生效中的同意欄位 "nickname,email"，且皆為選填並具預設使用目的
    And 會員 "m1@1111.com.tw" 對應用程式 "app-profile-only" 應有生效中的同意欄位 "nickname"，且皆為選填並具預設使用目的
    And 會員 "m1@1111.com.tw" 對應用程式 "app-revoked" 的生效中同意欄位應為空
    And 會員 "m1@1111.com.tw" 對應用程式 "member-web-spa" 的同意欄位應為空
    When 再次執行所有 DbContext 的 Migration
    Then 會員 "m1@1111.com.tw" 對應用程式 "app-both" 的同意欄位筆數仍應為 2

  Scenario: 單獨執行 DeveloperApi 或 IdentityApi Migration 且其他服務資料表不存在時仍可順利升級
    Given 一個全新的空白資料庫
    When 單獨套用 DeveloperApi 的最新 EF Core Migration
    Then 資料庫應存在資料表 "developer_application_field_consents" 且包含欄位 "id,application_id,stage,field,required,purpose"
    Given 另一個全新的空白資料庫
    When 單獨套用 IdentityApi 的最新 EF Core Migration
    Then 資料庫應存在資料表 "member_field_consents" 且包含欄位 "id,authorization_id,member_id,client_id,field,required,purpose,consented_at,revoked_at"
