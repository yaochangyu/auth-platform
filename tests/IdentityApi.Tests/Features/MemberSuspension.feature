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

  # 每種 Token 只有一個條件不符，其餘（簽章、效期、admin_api、role、sid、二階段驗證、資料庫身分）都合格：
  #   一般會員／employee：資料庫角色與 role claim 皆為該角色、含 admin_api、有效 sid
  #   缺少 admin_api 範疇／沒有 sid／role claim 為 member 但資料庫為 admin：資料庫為啟用中的 admin（amy）
  #   資料庫已撤銷為 member／已停權：role claim=admin、含 admin_api、有效 sid，使用獨立測試帳號
  #   未啟用二階段驗證：role claim=super_admin、含 admin_api、有效 sid，資料庫為尚未啟用 2FA 的 super_admin
  #   sub 不是會員識別碼：role=admin、含 admin_api、沒有 sid
  # 端點「復權」操作停權中的會員 "suspended@1111.com.tw"，驗證失敗時其狀態仍為 Suspended。
  Scenario Outline: 不符合條件的呼叫者無法使用任何會員停權管理端點
    Given 初始設定資料庫有一位已停權會員 "suspended@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 以 <呼叫者> 呼叫會員管理端點 "<端點>"
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 會員 "suspended@1111.com.tw" 的狀態應為 "Suspended"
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
      | role claim 為 member 但資料庫為 admin    | 搜尋 | 403    |
      | role claim 為 member 但資料庫為 admin    | 停權 | 403    |
      | role claim 為 member 但資料庫為 admin    | 復權 | 403    |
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

  Scenario: 管理員以完整 Email 不分大小寫搜尋會員，且只回傳規格定義的八個欄位
    When 管理員 "amy@1111.com.tw" 以 Email "BOB@1111.COM.TW" 搜尋會員
    Then 回應狀態碼應為 200
    And 會員搜尋結果應恰有 1 筆 "bob@1111.com.tw"，狀態為 "Active" 且 role 為 "member"
    And 會員搜尋結果第 1 筆的 authSource 應為 "database"
    And 會員搜尋結果每筆只含規格定義的八個欄位

  Scenario: 搜尋 LDAP 來源的管理員回傳 authSource 為 "ldap" 且 role 為 "admin"
    Given 初始設定資料庫有一位 LDAP 來源管理員 "ldap.admin@1111.com.tw"
    When 管理員 "root@1111.com.tw" 以 Email "ldap.admin@1111.com.tw" 搜尋會員
    Then 回應狀態碼應為 200
    And 會員搜尋結果應恰有 1 筆 "ldap.admin@1111.com.tw"，狀態為 "Active" 且 role 為 "admin"
    And 會員搜尋結果第 1 筆的 authSource 應為 "ldap"
    And 會員搜尋結果每筆只含規格定義的八個欄位

  Scenario: 搜尋部分 Email 或不存在的 Email 回傳空清單
    When 管理員 "amy@1111.com.tw" 以 Email "ob@1111.com.tw" 搜尋會員
    Then 回應狀態碼應為 200
    And 會員搜尋結果應為空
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
    Given 測試伺服器已啟用 Google 社群登入
    And 會員 "bob@1111.com.tw" 已啟用 Authenticator 二階段驗證並綁定 Google 社群帳號
    And 會員 "bob@1111.com.tw" 停權前以 Google 社群登入成功
    And 會員 "bob@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 與第二因子在兩台裝置登入並皆設為信任裝置
    And 會員 "bob@1111.com.tw" 已授權第三方應用取得 Access Token 與 Refresh Token
    And 會員 "bob@1111.com.tw" 有待驗證的二階段登入票證、未使用的重設密碼權杖與 Email 變更權杖
    When 管理員 "amy@1111.com.tw" 經由反向代理以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "帳號異常活動"，客戶端 IP 為 "198.51.100.7"
    Then 回應狀態碼應為 200
    And 回應的會員狀態應為 "Suspended"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 會員 "bob@1111.com.tw" 的 SecurityStamp 應已刷新
    And 兩台裝置的登入與信任裝置皆已失效
    And 會員 "bob@1111.com.tw" 的所有第三方授權與 Token 皆已撤銷
    And 會員 "bob@1111.com.tw" 的待驗證二階段登入票證、重設密碼權杖與 Email 變更權杖皆已失效
    And 稽核紀錄應有 1 筆 "member.disable"，操作者 "amy@1111.com.tw"、對象 "bob@1111.com.tw"、狀態由 "Active" 變為 "Suspended"、客戶端 IP 為 "198.51.100.7"
    And 該筆 "member.disable" 稽核紀錄的 details 應包含 authSource "database"
    And 應寄給 "bob@1111.com.tw" 一封停權通知信，不含停權原因 "帳號異常活動"、操作者 Email "amy@1111.com.tw" 與任何密碼
    When 會員 "bob@1111.com.tw" 嘗試以密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-suspended"
    When 會員 "bob@1111.com.tw" 嘗試以 Google 社群登入
    Then 應導回前端並帶上 "code=suspended"

  Scenario: 管理員停權 employee 帳號成功並寫入稽核紀錄
    Given 初始設定資料庫有一位員工會員 "emp@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "emp@1111.com.tw"，原因 "離職停權"
    Then 回應狀態碼應為 200
    And 回應的會員狀態應為 "Suspended"
    And 會員 "emp@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應有 1 筆 "member.disable"，操作者 "amy@1111.com.tw"、對象 "emp@1111.com.tw"、狀態由 "Active" 變為 "Suspended"

  # ---- 停權連帶緊急斷路 ----

  Scenario: 停權會員時只對其 Active 的開發者應用執行緊急斷路，涵蓋無 OAuth Client 應用，且不動其他狀態與他人應用
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"，含 2 把 API Key、1 個 OAuth Client 與其他會員的 2 筆授權及 2 個 Token
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-NoClient"，狀態 "Active"，含 1 把 API Key 且尚未建立 OAuth Client
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Suspended"，狀態 "Suspended"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Pending"，狀態 "PendingReview"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Rejected"，狀態 "Rejected"
    And 會員 "amy@1111.com.tw" 擁有應用專案 "Amy-Active"，狀態 "Active"，含 1 把 API Key
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "違反平台條款"
    Then 回應狀態碼應為 200
    And 回應的連帶斷路應用應僅包含 "Bob-Active-1" 與 "Bob-Active-NoClient"
    And 回應的斷路器統計應為作廢 3 把 API Key、2 筆授權、2 個 Token
    And 應用專案 "Bob-Active-1" 的狀態應為 "Suspended"，API Key、授權與 Token 皆已作廢，且 OAuth Client 標記為停用
    And 應用專案 "Bob-Active-NoClient" 的狀態應為 "Suspended"，且 API Key 已作廢
    And 應用專案 "Bob-Suspended" 的狀態應仍為 "Suspended"
    And 應用專案 "Bob-Pending" 的狀態應仍為 "PendingReview"
    And 應用專案 "Bob-Rejected" 的狀態應仍為 "Rejected"
    And 應用專案 "Amy-Active" 的狀態應仍為 "Active" 且 API Key 仍然有效
    And 稽核紀錄應有 1 筆 "member.disable"，details 註明連帶斷路應用數為 2
    And 稽核紀錄應有 1 筆 "application.suspend"，目標為 "Bob-Active-1" 且 details 註明因會員停權及 "bob@1111.com.tw" 識別碼
    And 稽核紀錄應有 1 筆 "application.suspend"，目標為 "Bob-Active-NoClient" 且 details 註明因會員停權及 "bob@1111.com.tw" 識別碼
    And 應寄給 "bob@1111.com.tw" 一封停權通知信，內文列出被斷路的應用名稱 "Bob-Active-1" 與 "Bob-Active-NoClient"，且不含停權原因 "違反平台條款" 與操作者 Email "root@1111.com.tw"

  Scenario: 尚未建立 developer_applications 資料表時停權仍成功且斷路 0 個
    Given developer_applications 資料表已不存在
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 200
    And 回應的連帶斷路應用應為空
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"

  # ---- 停權規則與失敗路徑 ----

  Scenario Outline: 無法直接停權自己、管理員或超級管理員
    Given 有管理員 "other-admin@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When <操作者角色> "<操作者>" 以密碼 "P@ssw0rd2026!" 停權 "<對象>"，原因 "測試"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/<錯誤>"
    And 會員 "<對象>" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信

    Examples:
      | 操作者角色 | 操作者            | 對象                   | 錯誤                         |
      | 超級管理員 | root@1111.com.tw  | root@1111.com.tw       | cannot-suspend-self          |
      | 超級管理員 | root@1111.com.tw  | amy@1111.com.tw        | cannot-suspend-administrator |
      | 管理員     | amy@1111.com.tw   | amy@1111.com.tw        | cannot-suspend-self          |
      | 管理員     | amy@1111.com.tw   | root@1111.com.tw       | cannot-suspend-administrator |
      | 管理員     | amy@1111.com.tw   | other-admin@1111.com.tw | cannot-suspend-administrator |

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
      | 狀態      | 錯誤                     |
      | Pending   | member-not-active        |
      | Suspended | member-already-suspended |

  Scenario: 停權不存在的會員回傳 404
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權不存在的會員，原因 "測試"
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"
    And 稽核紀錄應有 0 筆

  Scenario Outline: 停權原因空白或過長時回傳 400 且不計入操作者失敗次數
    When 管理員 "amy@1111.com.tw" 以密碼 "Wrong@pass2026!" 停權 "bob@1111.com.tw"，原因 "<原因測試>"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/validation-failed"
    And 會員 "amy@1111.com.tw" 的登入失敗次數應為 0
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆

    Examples:
      | 原因測試   |
      |            |
      | 僅空白字元 |
      | 超過500字  |

  Scenario: 停權時密碼錯誤不做任何變更並累計登入失敗次數，連續輸錯達退避與限流
    When 管理員 "amy@1111.com.tw" 以密碼 "Wrong@pass2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "amy@1111.com.tw" 的登入失敗次數應為 1
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信
    When 管理員 "amy@1111.com.tw" 再以錯誤密碼停權 "bob@1111.com.tw" 3 次
    And 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"

  Scenario: 沒有密碼的管理員無法執行停權
    Given 有沒有密碼的管理員 "social-admin@1111.com.tw"
    When 管理員 "social-admin@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-not-set"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"

  Scenario: 停權端點超過嘗試次數時限流
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    When 連續 16 次送出對已停權會員的停權請求
    Then 前 15 次回應皆不是 429
    And 回應狀態碼應為 429
    And 回應應包含 Retry-After 標頭

  # ---- 復權 ----

  Scenario: 管理員復權會員時恢復會員狀態，不自動恢復應用專案，且停權前舊憑證不復活
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-PreSuspended"，狀態 "Suspended"
    And 會員 "bob@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    And 會員 "bob@1111.com.tw" 已授權第三方應用取得 Access Token 與 Refresh Token
    And 管理員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "調查中"
    When 管理員 "amy@1111.com.tw" 經由反向代理以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "調查完成確認安全"，客戶端 IP 為 "198.51.100.8"
    Then 回應狀態碼應為 200
    And 回應的會員狀態應為 "Active"
    And 回應的仍為停用中應用清單應包含 "Bob-Active-1" 與 "Bob-PreSuspended"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 應用專案 "Bob-Active-1" 的狀態應仍為 "Suspended"
    And 應用專案 "Bob-PreSuspended" 的狀態應仍為 "Suspended"
    And 兩台裝置停權前的登入皆仍無效
    And 會員 "bob@1111.com.tw" 停權前的 Refresh Token 仍無法換票
    And 稽核紀錄應有 1 筆 "member.enable"，操作者 "amy@1111.com.tw"、對象 "bob@1111.com.tw"、狀態由 "Suspended" 變為 "Active"、客戶端 IP 為 "198.51.100.8"
    And 該筆 "member.enable" 稽核紀錄的 details 應包含 authSource "database"
    And 應寄給 "bob@1111.com.tw" 一封復權通知信，不含操作者 Email "amy@1111.com.tw" 與任何密碼
    When 會員 "bob@1111.com.tw" 以密碼 "P@ssw0rd2026!" 登入
    Then 登入應成功

  Scenario Outline: 無法直接復權停權中的管理員或超級管理員
    Given 有管理員 "other@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "<對象>" 的狀態改為 "Suspended"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "<對象>"，原因 "測試"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-reinstate-administrator"
    And 會員 "<對象>" 的狀態應為 "Suspended"
    And 稽核紀錄應有 0 筆

    Examples:
      | 對象              |
      | root@1111.com.tw  |
      | other@1111.com.tw |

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

  Scenario: 復權不存在的會員回傳 404
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權不存在的會員，原因 "測試"
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"
    And 稽核紀錄應有 0 筆

  Scenario: 復權時密碼錯誤不做任何變更並累計登入失敗次數，連續輸錯達退避
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    When 管理員 "amy@1111.com.tw" 以密碼 "Wrong@pass2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "amy@1111.com.tw" 的登入失敗次數應為 1
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應有 0 筆
    When 管理員 "amy@1111.com.tw" 再以錯誤密碼復權 "bob@1111.com.tw" 3 次
    And 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"

  Scenario: 復權端點超過嘗試次數時限流
    When 連續 16 次送出對啟用中會員的復權請求
    Then 前 15 次回應皆不是 429
    And 回應狀態碼應為 429
    And 回應應包含 Retry-After 標頭

  Scenario: 復權時若稽核資料表不存在或寫入失敗，回傳對應錯誤且維持 Suspended
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    And 稽核資料表已不存在
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"

  Scenario: 復權時若稽核寫入失敗，整個交易回滾且維持 Suspended
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    And 稽核資料表拒絕新增
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 不應寄出任何停權或復權通知信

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

  Scenario: 等鎖期間對象被升為管理員，停權回傳 409
    Given 測試持有管理員角色鎖
    When 管理員 "amy@1111.com.tw" 送出停權 "bob@1111.com.tw"
    And 1 個請求在等鎖時把對象 "bob@1111.com.tw" 改為 admin 後放開
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-suspend-administrator"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆

  Scenario: 兩位管理員同時停權同一會員時，只有一位成功，另一位回傳 409
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    And 測試持有管理員角色鎖
    When 管理員 "amy@1111.com.tw" 與超級管理員 "root@1111.com.tw" 送出停權 "bob@1111.com.tw"
    And 等到 2 個請求在等鎖後放開並收集停權結果
    Then 兩個回應應為一個 200 與一個 409（member-already-suspended）
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應僅有 1 筆 "member.disable" 與 1 筆 "application.suspend"
    And 應僅寄出 1 封停權通知信給 "bob@1111.com.tw"

  Scenario: 停權時若稽核資料表尚未建立，回傳 503 且不做任何變更
    Given 稽核資料表已不存在
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"

  # #175：沒有應用專案時，唯一的稽核寫入是 member.disable。
  Scenario: 停權沒有應用專案的會員時稽核寫入失敗，回傳 503 且維持 Active
    Given 稽核資料表拒絕新增
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 不應寄出任何停權通知信

  Scenario: 停權時若稽核寫入失敗，整個交易回滾（含連帶斷路、OpenIddict 與信任裝置）
    Given 會員 "bob@1111.com.tw" 已啟用 Authenticator 二階段驗證
    And 會員 "bob@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 與第二因子登入並設為信任裝置
    And 會員 "bob@1111.com.tw" 已授權第三方應用取得 Access Token 與 Refresh Token
    And 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"，含 1 把 API Key、1 個 OAuth Client 與其他會員的 1 筆授權及 1 個 Token
    And 稽核資料表拒絕新增
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 會員 "bob@1111.com.tw" 的登入與信任裝置仍然有效
    And 會員 "bob@1111.com.tw" 的第三方授權與 Token 仍然有效
    And 應用專案 "Bob-Active-1" 的狀態應仍為 "Active"、API Key 與他人授權及 Token 仍然有效，且 OAuth Client 未被標記為停用
    And 不應寄出任何停權通知信

  # #175：只有稽核寫不進去才算稽核未就緒，其他資料庫錯誤照實回 500。
  Scenario: 停權連帶斷路時發生與稽核無關的資料庫錯誤，回傳 500 且整個交易回滾
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    And 應用專案資料表拒絕更新
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 500
    And 會員 "bob@1111.com.tw" 的狀態應為 "Active"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權通知信

  Scenario Outline: 停權或復權提交時發生與稽核無關的資料庫錯誤，回傳 500 且整個交易回滾
    Given 會員 "bob@1111.com.tw" 的狀態改為 "<原狀態>"
    And 會員異動在交易提交時被資料庫拒絕
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 500
    And 會員 "bob@1111.com.tw" 的狀態應為 "<原狀態>"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何停權或復權通知信

    Examples:
      | 動作 | 原狀態    |
      | 停權 | Active    |
      | 復權 | Suspended |

  # ---- #216：收斂角色鎖、稽核寫入與稽核表檢查前的保護 ----

  Scenario Outline: 取不到角色鎖時停權與復權回 500 且不做任何變更
    Given 會員 "bob@1111.com.tw" 的狀態改為 "<原狀態>"
    And 目前資料庫取得角色鎖會失敗
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 500
    And 會員 "bob@1111.com.tw" 的狀態應為 "<原狀態>"
    And 稽核紀錄應有 0 筆

    Examples:
      | 動作 | 原狀態    |
      | 停權 | Active    |
      | 復權 | Suspended |

  Scenario: 取得角色鎖的當下操作者失去管理員身分，復權不生效
    Given 會員 "bob@1111.com.tw" 的狀態改為 "Suspended"
    And 取得角色鎖的當下把 "amy@1111.com.tw" 改為 "member"
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 403
    And 會員 "bob@1111.com.tw" 的狀態應為 "Suspended"
    And 稽核紀錄應有 0 筆

  Scenario Outline: 稽核資料表不存在時停權與復權在任何寫入之前就回 503
    Given 會員 "bob@1111.com.tw" 的狀態改為 "<原狀態>"
    And 稽核資料表已不存在
    And 寫入資料表 "outbox_messages" 會被拒絕
    When 管理員 "amy@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "bob@1111.com.tw"，原因 "測試"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"

    Examples:
      | 動作 | 原狀態    |
      | 停權 | Active    |
      | 復權 | Suspended |

  Scenario: 停權、連帶斷路與復權的稽核逐欄內容
    Given 會員 "bob@1111.com.tw" 擁有應用專案 "Bob-Active-1"，狀態 "Active"
    When 管理員 "amy@1111.com.tw" 經由反向代理以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "帳號異常"，客戶端 IP 為 "::ffff:198.51.100.7"
    Then 回應狀態碼應為 200
    And 稽核紀錄 "member.disable" 逐欄應為
      | 欄位            | 值                                                                                                  |
      | occurred_at     | 現在                                                                                                |
      | actor_member_id | {會員:amy@1111.com.tw}                                                                              |
      | client_ip       | ::ffff:198.51.100.7                                                                                 |
      | target_type     | member                                                                                              |
      | target_id       | {會員:bob@1111.com.tw}                                                                              |
      | before_json     | {"status":"Active"}                                                                                 |
      | after_json      | {"status":"Suspended"}                                                                              |
      | details_json    | {"email":"bob@1111.com.tw","authSource":"database","reason":"帳號異常","suspendedApplications":1} |
    And 稽核紀錄 "application.suspend" 逐欄應為
      | 欄位            | 值                                                                                                                                                                     |
      | occurred_at     | 現在                                                                                                                                                                   |
      | actor_member_id | {會員:amy@1111.com.tw}                                                                                                                                                 |
      | client_ip       | ::ffff:198.51.100.7                                                                                                                                                    |
      | target_type     | application                                                                                                                                                            |
      | target_id       | {應用:Bob-Active-1}                                                                                                                                                    |
      | before_json     | {"status":"Active"}                                                                                                                                                    |
      | after_json      | {"status":"Suspended"}                                                                                                                                                 |
      | details_json    | {"reason":"帳號異常","clientId":"{client:Bob-Active-1}","revokedApiKeys":0,"revokedAuthorizations":0,"revokedTokens":0,"suspendedMemberId":"{會員:bob@1111.com.tw}"} |
    When 管理員 "amy@1111.com.tw" 經由反向代理以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "調查完成"，客戶端 IP 為 "::ffff:198.51.100.8"
    Then 回應狀態碼應為 200
    And 稽核紀錄 "member.enable" 逐欄應為
      | 欄位            | 值                                                                       |
      | occurred_at     | 現在                                                                     |
      | actor_member_id | {會員:amy@1111.com.tw}                                                   |
      | client_ip       | ::ffff:198.51.100.8                                                      |
      | target_type     | member                                                                   |
      | target_id       | {會員:bob@1111.com.tw}                                                   |
      | before_json     | {"status":"Suspended"}                                                   |
      | after_json      | {"status":"Active"}                                                      |
      | details_json    | {"email":"bob@1111.com.tw","authSource":"database","reason":"調查完成"} |
