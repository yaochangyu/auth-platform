Feature: 升版時既有管理員升為超級管理員
  身為部署平台的人
  我希望升版後既有管理員自動成為超級管理員並留下稽核
  以便升版後仍有人能管理管理員

  # #123；規格 openldap-integration.md §10.1。每個情境使用獨立資料庫：先停在本功能之前的版本、寫入資料，再套用 migration。
  # audit_logs 由 admin-api 的 migration 建立；全新環境可能尚不存在。

  Scenario: admin 全部升為超級管理員（含停權中），其他會員不變，寫一筆稽核
    Given 資料庫停在超級管理員功能之前的版本，且已建立稽核資料表
    And 舊版資料庫有下列會員
      | Email            | 角色   | 狀態      |
      | a1@1111.com.tw   | admin  | Active    |
      | a2@1111.com.tw   | admin  | Suspended |
      | m1@1111.com.tw   | member | Active    |
    When 套用超級管理員功能的資料庫 migration
    Then 舊版資料庫中各會員的角色應為
      | Email            | 角色        |
      | a1@1111.com.tw   | super_admin |
      | a2@1111.com.tw   | super_admin |
      | m1@1111.com.tw   | member      |
    And 舊版資料庫應有 1 筆 "super_admin.migrate" 稽核，涵蓋 "a1@1111.com.tw、a2@1111.com.tw"
    When 套用超級管理員功能的資料庫 migration
    Then 舊版資料庫應有 1 筆 "super_admin.migrate" 稽核，涵蓋 "a1@1111.com.tw、a2@1111.com.tw"

  Scenario: 沒有任何 admin 時不寫稽核
    Given 資料庫停在超級管理員功能之前的版本，且已建立稽核資料表
    And 舊版資料庫有下列會員
      | Email          | 角色   | 狀態   |
      | m1@1111.com.tw | member | Active |
    When 套用超級管理員功能的資料庫 migration
    Then 舊版資料庫的稽核紀錄應有 0 筆

  Scenario: 稽核資料表不存在時 migration 仍成功
    Given 資料庫停在超級管理員功能之前的版本，但沒有稽核資料表
    And 舊版資料庫有下列會員
      | Email          | 角色  | 狀態   |
      | a1@1111.com.tw | admin | Active |
    When 套用超級管理員功能的資料庫 migration
    Then 舊版資料庫中各會員的角色應為
      | Email          | 角色        |
      | a1@1111.com.tw | super_admin |

  Scenario: 降版時超級管理員改回 admin
    Given 資料庫停在超級管理員功能之前的版本，且已建立稽核資料表
    And 舊版資料庫有下列會員
      | Email          | 角色   | 狀態   |
      | a1@1111.com.tw | admin  | Active |
      | m1@1111.com.tw | member | Active |
    When 套用超級管理員功能的資料庫 migration
    And 降回超級管理員功能之前的版本
    Then 舊版資料庫中各會員的角色應為
      | Email          | 角色   |
      | a1@1111.com.tw | admin  |
      | m1@1111.com.tw | member |
