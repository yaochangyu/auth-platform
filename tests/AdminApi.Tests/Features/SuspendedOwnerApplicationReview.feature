@suspended-owner-application-review
Feature: 停權中會員的應用專案審核限制
  身為平台管理員
  我希望在應用專案清單與詳情中看到擁有者的停權狀態，並阻止對停權中會員的應用核准或取消停用
  以便不會在會員停權期間意外放行或重啟其開發者應用

  # #124；規格 docs/specs/openldap-integration.md §5.8。

  Background:
    Given 初始化 Admin API 測試伺服器

  Scenario: 應用專案清單與詳情應顯示擁有者的停權狀態
    Given 平台上有應用專案 "A1"，擁有者 "Alice"（狀態為 "Suspended"），狀態 "Suspended"
    When 管理員 "Root" 查詢全平台應用程式，狀態篩選 ""
    Then 回應狀態碼應為 200
    And 清單中專案 "A1" 的擁有者狀態應為 "Suspended"
    When 管理員 "Root" 查看專案 "A1" 的詳情
    Then 回應狀態碼應為 200
    And 詳情的擁有者狀態應為 "Suspended"

  Scenario Outline: 擁有者停權期間不可核准或取消停用應用專案
    Given 平台上有應用專案 "A1"，擁有者 "Alice"（狀態為 "Suspended"），狀態 "<初始狀態>"
    And 專案 "A1" 已建立對應狀態的 OAuth Client
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Active"，原因 "嘗試恢復"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/owner-suspended"
    And 專案 "A1" 的狀態仍為 "<初始狀態>"
    And 專案 "A1" 的 OAuth Client 應仍維持 "<Client標記>"
    When 管理員 "Root" 查詢專案 "A1" 的稽核紀錄
    Then 稽核紀錄應有 0 筆
    And 不應寄出任何審核通知信

    Examples:
      | 初始狀態      | Client標記 |
      | PendingReview | 待審核     |
      | Suspended     | 停用       |

  Scenario Outline: 擁有者停權期間仍可退件或停用應用專案
    Given 平台上有應用專案 "A1"，擁有者 "Alice"（狀態為 "Suspended"），狀態 "<初始狀態>"
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "<目標狀態>"，原因 "合規處置"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "<目標狀態>"

    Examples:
      | 初始狀態      | 目標狀態  |
      | PendingReview | Rejected  |
      | Active        | Suspended |

  Scenario: 擁有者復權後即可取消停用其應用專案
    Given 平台上有應用專案 "A1"，擁有者 "Alice"（狀態為 "Suspended"），狀態 "Suspended"
    And 擁有者 "Alice" 的狀態已恢復為 "Active"
    When 管理員 "Root" 將專案 "A1" 的狀態改為 "Active"，原因 "擁有者已復權，確認安全後恢復"
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "Active"

  # A2：admin-api 先鎖會員列 (FOR SHARE) 再鎖應用列 (FOR UPDATE)，與停權同一順序避免互鎖與漏斷路。
  Scenario: 核准與停權並行時，等待擁有者鎖後讀到已停權應回傳 409
    Given 平台上有應用專案 "A1"，擁有者 "Alice"（狀態為 "Active"），狀態 "PendingReview"
    And 專案 "A1" 已建立對應狀態的 OAuth Client
    And 測試連線先鎖住擁有者 "Alice" 並改為 "Suspended"（尚未提交）
    When 管理員 "Root" 非同步送出將專案 "A1" 的狀態改為 "Active"，原因 "核准"
    And 等到核准請求進入等待擁有者鎖後提交測試交易
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/owner-suspended"
    And 專案 "A1" 的狀態仍為 "PendingReview"
