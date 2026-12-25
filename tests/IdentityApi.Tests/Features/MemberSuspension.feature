@member-suspension
Feature: 會員停權、復權與連帶緊急斷路
  身為平台管理員
  我希望能夠停權違規或異常的一般會員與員工，並在確認安全後予以復權
  以便即時阻斷該會員的所有登入、Session、授權與啟用中開發者應用，且所有異動皆留有稽核紀錄

  # #124；規格 docs/specs/openldap-integration.md §5.7、§5.8、§6；ADR-0017、ADR-0018。
  # 本單只處理資料庫帳號部分，LDAP 同步由後續單處理。
  # 「超級管理員 X」＝ role=super_admin、Active、已啟用二階段驗證；「管理員 X」＝ role=admin 的 Active 會員。
  # 操作者的管理 Token＝含 admin_api、role 與資料庫相同、sid 指向其有效 Session 的 Access Token。

  Background:
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有管理員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "bob@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  # ---- 存取控制 ----

  Scenario Outline: 不符合條件的呼叫者無法使用任何會員停權管理端點
    When 以 <呼叫者> 呼叫會員管理端點 "<端點>"
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆

    Examples:
      | 呼叫者                                   | 端點 | 狀態碼 |
      | 未帶任何憑證                             | 搜尋 | 401    |
      | 未帶任何憑證                             | 停權 | 401    |
      | 未帶任何憑證                             | 復權 | 401    |
      | 管理員的 Session Cookie                  | 搜尋 | 401    |
      | 管理員的 Session Cookie                  | 停權 | 401    |
      | 管理員的 Session Cookie                  | 復權 | 401    |
      | 一般會員的 Access Token                  | 搜尋 | 403    |
      | 一般會員的 Access Token                  | 停權 | 403    |
      | 一般會員的 Access Token                  | 復權 | 403    |
      | employee 的 Access Token                 | 搜尋 | 403    |
      | employee 的 Access Token                 | 停權 | 403    |
      | employee 的 Access Token                 | 復權 | 403    |
      | 缺少 admin_api 範疇的管理員 Token        | 搜尋 | 403    |
      | 缺少 admin_api 範疇的管理員 Token        | 停權 | 403    |
      | 缺少 admin_api 範疇的管理員 Token        | 復權 | 403    |
      | 沒有 sid 的管理員 Token                  | 搜尋 | 403    |
      | 沒有 sid 的管理員 Token                  | 停權 | 403    |
      | 沒有 sid 的管理員 Token                  | 復權 | 403    |
      | 資料庫已撤銷為 member 的管理員 Token     | 搜尋 | 403    |
      | 資料庫已撤銷為 member 的管理員 Token     | 停權 | 403    |
      | 資料庫已撤銷為 member 的管理員 Token     | 復權 | 403    |
      | 已停權管理員的 Token                     | 搜尋 | 403    |
      | 已停權管理員的 Token                     | 停權 | 403    |
      | 已停權管理員的 Token                     | 復權 | 403    |
      | 未啟用二階段驗證的超級管理員 Token       | 搜尋 | 403    |
      | 未啟用二階段驗證的超級管理員 Token       | 停權 | 403    |
      | 未啟用二階段驗證的超級管理員 Token       | 復權 | 403    |
      | sub 不是會員識別碼的 Token               | 搜尋 | 403    |
      | sub 不是會員識別碼的 Token               | 停權 | 403    |
      | sub 不是會員識別碼的 Token               | 復權 | 403    |

  # ---- 搜尋會員 ----

  Scenario: 管理員以完整 Email 不分大小寫搜尋會員
    When 管理員 "amy@1111.com.tw" 以 Email "BOB@1111.COM.TW" 搜尋會員
    Then 回應狀態碼應為 200
    And 會員搜尋結果應包含 "bob@1111.com.tw"，狀態為 "Active" 且 role 為 "member"

  Scenario: 搜尋不存在的 Email 回傳空清單
    When 管理員 "amy@1111.com.tw" 以 Email "nobody@1111.com.tw" 搜尋會員
    Then 回應狀態碼應為 200
    And 會員搜尋結果應為空

  Scenario Outline: 搜尋會員的 email 參數缺少或格式錯誤時回傳 400
    When 管理員 "amy@1111.com.tw" 以原始參數 "<參數>" 搜尋會員
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details

    Examples:
      | 參數             |
      |                  |
      | not-an-email     |

  # ---- 停權成功與阻斷效果 ----

  Scenario: 管理員停權一般會員時，撤銷所有 Session、授權、Token、信任裝置與未用權杖，並寫入稽核與寄通知信
    Given 會員 "bob@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入並皆設為信任裝置
    And 會員 "bob@1111.com.tw" 已授權第三方應用取得 Access Token 與 Refresh Token
    And 會員 "bob@1111.com.tw" 有未使用的重設密碼權杖
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "帳號異常活動"
    Then 回應狀態碼應為 200
    And 回應的會員狀態應為 "Suspended"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 會員 "bob@1111.com.tw" 的 SecurityStamp 應已刷新
    And 兩台裝置的登入與信任裝置皆已失效
    And 會員 "bob@1111.com.tw" 的所有第三方授權與 Token 皆已撤銷
    And 會員 "bob@1111.com.tw" 的未使用重設密碼權杖應已失效
    And 稽核紀錄應有 1 筆 "member.disable"，操作者 "amy@1111.com.tw"、對象 "bob@1111.com.tw"、狀態由 "Active" 變為 "Suspended"
    And 應寄給 "bob@1111.com.tw" 一封停權通知信，內文含原因 "帳號異常活動" 且不含任何密碼
    When 會員 "bob@1111.com.tw" 嘗試以密碼 "P@ssw0rd2026!" 登入
    Then 登入應被拒絕
    When 會員 "bob@1111.com.tw" 嘗試以社群登入
    Then 登入應被拒絕

  # ---- 停權連帶緊急斷路 ----

  Scenario: 停權會員時只對其 Active 的開發者應用執行緊急斷路，PendingReview 與 Rejected 不動，也不影響他人應用
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"，含 2 把 API Key、1 個 OAuth Client 與其他會員的 2 筆授權及 2 個 Token
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Suspended"，狀態 "Suspended"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Pending"，狀態 "PendingReview"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Rejected"，狀態 "Rejected"
    And 會員 "amy@1111.com.tw" 擁有應用專案 "Amy-Active"，狀態 "Active"，含 1 把 API Key
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "違反平台條款"
    Then 回應狀態碼應為 200
    And 回應的連帶斷路應用應僅包含 "Bob-Active-1"
    And 應用專案 "Bob-Active-1" 的狀態應為 "Suspended"，API Key、授權與 Token 皆已作廢，且 OAuth Client 標記為停用
    And 應用專案 "Bob-Suspended" 的狀態應仍為 "Suspended"
    And 應用專案 "Bob-Pending" 的狀態應仍為 "PendingReview"
    And 應用專案 "Bob-Rejected" 的狀態應仍為 "Rejected"
    And 應用專案 "Amy-Active" 的狀態應仍為 "Active" 且 API Key 仍然有效
    And 稽核紀錄應有 1 筆 "member.disable"，details 註明連帶斷路應用數為 1
    And 稽核紀錄應有 1 筆 "application.suspend"，目標為 "Bob-Active-1" 且 details 註明因會員停權及 "bob@1111.com.tw" 識別碼
    And 應寄給 "bob@1111.com.tw" 一封停權通知信，內文列出被斷路的應用名稱 "Bob-Active-1"

  # ---- 停權規則與失敗路徑 ----

  Scenario Outline: 無法直接停權管理員或超級管理員
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "<對象>"，原因 "測試"
    Then 回應狀態碼應為 <狀態碼>
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/<錯誤>"
    And 會員 "<對象>" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信

    Examples:
      | 對象              | 狀態碼 | 錯誤                          |
      | root@1111.com.tw  | 409    | cannot-suspend-self           |
      | amy@1111.com.tw   | 409    | cannot-suspend-administrator  |

  Scenario: 撤銷管理員身分後即可予以停權
    Given 超級管理員 "root@1111.com.tw" 已撤銷 "amy@1111.com.tw" 的管理員身分
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "amy@1111.com.tw"，原因 "離職停權"
    Then 回應狀態碼應為 200
    And 會員 "amy@1111.com.tw" 的狀態應為 "Suspended"

  Scenario Outline: 只能停權 Active 狀態的會員
    Given 會員 "bob@1111.com.tw" 的狀態改為 "<狀態>"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/<錯誤>"
    And 會員 "bob@1111.com.tw" 的狀態應為 "<狀態>"
    And 稽核紀錄應有 0 筆

    Examples:
      | 狀態      | 錯誤                      |
      | Pending   | member-not-active         |
      | Suspended | member-already-suspended  |

  Scenario: 停權不存在的會員回傳 404
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權不存在的會員，原因 "測試"
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"
    And 稽核紀錄應有 0 筆

  Scenario: 停權未填寫原因回傳 400
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 ""
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆

  Scenario: 停權時密碼錯誤不做任何變更並累計登入失敗次數
    When 管理員 "amy@1111.com.tw" 以密碼 "Wrong@pass2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "amy@1111.com.tw" 的登入失敗次數應為 1
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信

  # ---- 復權 ----

  Scenario: 管理員復權會員時恢復會員狀態，但不自動恢復停用中的應用專案
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-PreSuspended"，狀態 "Suspended"
    And 管理員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "調查中"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "調查完成確認安全"
    Then 回應狀態碼應為 200
    And 回應的會員狀態應為 "Active"
    And 回應的仍為停用中應用清單應包含 "Bob-Active-1" 與 "Bob-PreSuspended"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 應用專案 "Bob-Active-1" 的狀態應仍為 "Suspended"
    And 應用專案 "Bob-PreSuspended" 的狀態應仍為 "Suspended"
    And 稽核紀錄應有 1 筆 "member.enable"，操作者 "amy@1111.com.tw"、對象 "bob@1111.com.tw"、狀態由 "Suspended" 變為 "Active"
    And 應寄給 "bob@1111.com.tw" 一封復權通知信
    When 會員 "bob@1111.com.tw" 以密碼 "P@ssw0rd2026!" 登入
    Then 登入應成功

  Scenario Outline: 只能復權 Suspended 狀態的會員
    Given 會員 "bob@1111.com.tw" 的狀態改為 "<狀態>"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-suspended"
    And 會員 "bob@1111.com.tw" 的狀態應為 "<狀態>"
    And 稽核紀錄應有 0 筆

    Examples:
      | 狀態    |
      | Active  |
      | Pending |

  Scenario: 復權時密碼錯誤不做任何變更並累計登入失敗次數
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    When 管理員 "amy@1111.com.tw" 以密碼 "Wrong@pass2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "amy@1111.com.tw" 的登入失敗次數應為 1
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應有 0 筆

  # ---- 並行與交易邊界 ----

  # 由測試的另一條連線先持有 administrator-roles 的 advisory lock，確認請求已在等待後才放開。
  Scenario: 等鎖期間操作者被撤銷管理員身分，停權不生效
    Given 測試持有管理員角色鎖
    When 管理員 "amy@1111.com.tw" 送出停權 "bob@1111.com.tw"
    And 1 個請求在等鎖時把 "amy@1111.com.tw" 改為 member 後放開
    Then 回應狀態碼應為 403
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信

  Scenario: 兩位管理員同時停權同一會員時，只有一位成功，另一位回傳 409
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    When 管理員 "amy@1111.com.tw" 與超級管理員 "root@1111.com.tw" 同時停權 "bob@1111.com.tw"
    Then 應有 1 個回應為 200 且 1 個回應為 409
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應僅有 1 筆 "member.disable" 與 1 筆 "application.suspend"

  Scenario: 停權時若稽核資料表尚未建立，回傳 503 且不做任何變更
    Given 稽核資料表尚未建立
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"

  Scenario: 停權時若稽核寫入失敗，整個交易回滾（含連帶斷路與 Session 撤銷）
    Given 會員 "bob@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 登入
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"，含 1 把 API Key
    And 稽核資料表拒絕新增
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 500
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 會員 "bob@1111.com.tw" 的登入仍然有效
    And 應用專案 "Bob-Active-1" 的狀態應仍為 "Active" 且 API Key 仍然有效
    And 不應寄出任何停權通知信
