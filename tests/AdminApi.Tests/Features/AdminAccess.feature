Feature: 管理後台存取控制
  身為平台營運
  我希望只有管理員能使用管理端點
  以便一般會員與第三方應用程式即使拿到有效的 Access Token 也無法審核應用程式或查看稽核紀錄

  Background:
    Given 初始化 Admin API 測試伺服器

  # 「一般會員（role 為 member）」「沒有 role」「缺少 admin_api 範疇」三列與「沒有 sid」，sub 與 sid 都指向資料庫中
  # 啟用中的管理員與其有效 Session：唯一不符的就是該列所述的條件（#111）。
  Scenario Outline: 只有具備 admin_api 範疇且角色為 admin 的 Access Token 才能存取
    When 以 <Token 情況> 查詢全平台應用程式
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details

    Examples:
      | Token 情況                                        | 狀態碼 |
      | 未帶 Access Token                                 | 401    |
      | 偽造的 Access Token                               | 401    |
      | 已過期的 Access Token                             | 401    |
      | 使用未知金鑰簽署的 Access Token                   | 401    |
      | 一般會員（role 為 member）的 Access Token         | 403    |
      | 沒有 role 的 Access Token                         | 403    |
      | 有 admin 角色但缺少 admin_api 範疇的 Access Token | 403    |
      | sub 不是有效會員識別碼的 Access Token             | 403    |
      | 沒有 sid 的管理員 Access Token                    | 403    |

  Scenario: 管理員可以存取
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 ""
    Then 回應狀態碼應為 200

  Scenario Outline: 一般會員無法使用任何管理端點
    When 一般會員 "Mallory" 嘗試<動作>
    Then 回應狀態碼應為 403

    Examples:
      | 動作         |
      | 查詢應用程式 |
      | 查看應用程式詳情 |
      | 停用應用程式 |
      | 查詢稽核紀錄 |

  # #111：Access Token 效期內也要以資料庫現值為準。異動前先成功呼叫一次，異動後沿用同一個 Token。
  Scenario Outline: 資料庫異動後，未過期的管理員 Token 立即失效
    Given 平台上有應用專案 "Shop"，擁有者 "Dev"，狀態 "Active"
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 ""
    Then 回應狀態碼應為 200
    Given 管理員 "Root" <異動>
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 ""
    Then 回應狀態碼應為 403
    And 回應應為 Problem Details
    When 管理員 "Root" 查詢專案 "Shop" 的稽核紀錄
    Then 回應狀態碼應為 403
    When 管理員 "Root" 將專案 "Shop" 的狀態改為 "Suspended"，原因 "入侵"
    Then 回應狀態碼應為 403

    Examples:
      | 異動                             |
      | 已被撤銷                         |
      | 已被停權                         |
      | 的會員資料不存在                 |
      | 的 Session 已撤銷                |
      | 已被撤銷 Session 後又重新指派    |
