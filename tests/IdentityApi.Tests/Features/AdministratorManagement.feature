@administrator-management
Feature: 管理員指派與撤銷
  身為平台管理員
  我希望在管理後台指派與撤銷管理員
  以便不必直接修改資料庫，且每次異動都可追查

  # 每個情境使用獨立的空資料庫：管理員人數是全資料庫狀態。
  # 「超級管理員 X」＝ role=super_admin、Active、已啟用二階段驗證的會員（#123）；「管理員 X」＝ role=admin 的 Active 會員。
  # 操作者的管理 Token＝含 admin_api、role 與資料庫相同、sid 指向其有效 Session 的 Access Token。
  # 升級、降級超級管理員與二階段驗證限制見 SuperAdministratorManagement.feature、SuperAdminTwoFactor.feature。

  Background:
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  # ---- 存取控制 ----

  # 每種 Token 只有一個條件不符，其餘（簽章、效期、admin_api、role、sid、二階段驗證、資料庫身分）都合格：
  #   一般會員／employee：資料庫角色與 role claim 皆為該角色、含 admin_api、有效 sid
  #   啟用中 admin：資料庫與 claim 皆為 admin、已啟用二階段驗證（#123：admin 不再能管理管理員）
  #   缺範疇／role 不是 super_admin（claim 為 admin）／沒有 sid：資料庫為啟用中的超級管理員 root
  #   資料庫已降為 admin／已停權／未啟用二階段驗證：role claim=super_admin、含 admin_api、有效 sid，使用 root 以外的會員
  #   sub 不是會員識別碼：role=super_admin、含 admin_api、沒有 sid（Client Credentials 的樣子）
  # 端點「升級」＝ POST /super-admins（對象 amy）、「降級」＝ POST /super-admins/revocations（對象 root）。
  Scenario Outline: 不符合條件的呼叫者無法使用任何管理員端點
    When 以 <呼叫者> 呼叫管理員端點 "<端點>"
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details
    And 會員 "root@1111.com.tw" 的角色應為 "super_admin"
    And 會員 "amy@1111.com.tw" 的角色應為 "member"
    And 稽核紀錄應有 0 筆

    Examples:
      | 呼叫者 | 端點 | 狀態碼 |
      | 未帶任何憑證 | 清單 | 401 |
      | 未帶任何憑證 | 搜尋 | 401 |
      | 未帶任何憑證 | 指派 | 401 |
      | 未帶任何憑證 | 撤銷 | 401 |
      | 未帶任何憑證 | 升級 | 401 |
      | 未帶任何憑證 | 降級 | 401 |
      | 超級管理員的 Session Cookie | 清單 | 401 |
      | 超級管理員的 Session Cookie | 搜尋 | 401 |
      | 超級管理員的 Session Cookie | 指派 | 401 |
      | 超級管理員的 Session Cookie | 撤銷 | 401 |
      | 超級管理員的 Session Cookie | 升級 | 401 |
      | 超級管理員的 Session Cookie | 降級 | 401 |
      | 一般會員的 Access Token | 清單 | 403 |
      | 一般會員的 Access Token | 搜尋 | 403 |
      | 一般會員的 Access Token | 指派 | 403 |
      | 一般會員的 Access Token | 撤銷 | 403 |
      | 一般會員的 Access Token | 升級 | 403 |
      | 一般會員的 Access Token | 降級 | 403 |
      | employee 的 Access Token | 清單 | 403 |
      | employee 的 Access Token | 搜尋 | 403 |
      | employee 的 Access Token | 指派 | 403 |
      | employee 的 Access Token | 撤銷 | 403 |
      | employee 的 Access Token | 升級 | 403 |
      | employee 的 Access Token | 降級 | 403 |
      | 啟用中 admin 的 Access Token | 清單 | 403 |
      | 啟用中 admin 的 Access Token | 搜尋 | 403 |
      | 啟用中 admin 的 Access Token | 指派 | 403 |
      | 啟用中 admin 的 Access Token | 撤銷 | 403 |
      | 啟用中 admin 的 Access Token | 升級 | 403 |
      | 啟用中 admin 的 Access Token | 降級 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 清單 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 搜尋 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 指派 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 撤銷 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 升級 | 403 |
      | 缺少 admin_api 範疇的超級管理員 Token | 降級 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 清單 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 搜尋 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 指派 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 撤銷 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 升級 | 403 |
      | role 不是 super_admin 的超級管理員 Token | 降級 | 403 |
      | 沒有 sid 的超級管理員 Token | 清單 | 403 |
      | 沒有 sid 的超級管理員 Token | 搜尋 | 403 |
      | 沒有 sid 的超級管理員 Token | 指派 | 403 |
      | 沒有 sid 的超級管理員 Token | 撤銷 | 403 |
      | 沒有 sid 的超級管理員 Token | 升級 | 403 |
      | 沒有 sid 的超級管理員 Token | 降級 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 清單 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 搜尋 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 指派 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 撤銷 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 升級 | 403 |
      | role 為 super_admin 但資料庫已降為 admin 的 Token | 降級 | 403 |
      | 已停權超級管理員的 Token | 清單 | 403 |
      | 已停權超級管理員的 Token | 搜尋 | 403 |
      | 已停權超級管理員的 Token | 指派 | 403 |
      | 已停權超級管理員的 Token | 撤銷 | 403 |
      | 已停權超級管理員的 Token | 升級 | 403 |
      | 已停權超級管理員的 Token | 降級 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 清單 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 搜尋 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 指派 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 撤銷 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 升級 | 403 |
      | 未啟用二階段驗證的超級管理員 Token | 降級 | 403 |
      | sub 不是會員識別碼的 Token | 清單 | 403 |
      | sub 不是會員識別碼的 Token | 搜尋 | 403 |
      | sub 不是會員識別碼的 Token | 指派 | 403 |
      | sub 不是會員識別碼的 Token | 撤銷 | 403 |
      | sub 不是會員識別碼的 Token | 升級 | 403 |
      | sub 不是會員識別碼的 Token | 降級 | 403 |

  # ---- 清單與搜尋 ----

  Scenario: 清單列出 admin 與 super_admin 且只回規格定義的欄位
    Given 有管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 管理員 "root@1111.com.tw" 查詢管理員清單
    Then 回應狀態碼應為 200
    And 管理員清單應依序為 "root@1111.com.tw、second@1111.com.tw"
    And 清單每筆只含規格定義的八個欄位
    And 清單中 "root@1111.com.tw" 的 role 應為 "super_admin" 且 isAdministrator 為 true
    And 清單中 "second@1111.com.tw" 的 role 應為 "admin" 且 isAdministrator 為 true

  Scenario Outline: 以完整 Email 搜尋指派對象
    When 管理員 "root@1111.com.tw" 以 Email "<查詢>" 搜尋指派對象
    Then 回應狀態碼應為 200
    And 搜尋結果應有 <筆數> 筆
    And 清單每筆只含規格定義的八個欄位

    Examples:
      | 查詢               | 筆數 |
      | amy@1111.com.tw    | 1    |
      | AMY@1111.com.tw    | 1    |
      | my@1111.com.tw     | 0    |
      | nobody@1111.com.tw | 0    |

  Scenario Outline: 搜尋的 Email 缺少或格式錯誤
    When 管理員 "root@1111.com.tw" 以 Email "<查詢>" 搜尋指派對象
    Then 回應狀態碼應為 400

    Examples:
      | 查詢 |
      |      |
      | amy  |

  # ---- 指派 ----

  Scenario: 指派啟用中的會員為管理員
    Given 請求來源 IP 為 "198.51.100.23"
    And 會員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    And "amy@1111.com.tw" 持有指派前簽發、帶 sid 的 Token
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 201
    And 會員 "amy@1111.com.tw" 的角色應為 "admin"
    And 會員 "amy@1111.com.tw" 的 SecurityStamp 應已刷新
    And 會員 "amy@1111.com.tw" 的所有 Session 皆已撤銷
    And 兩台裝置的登入皆已失效
    And 稽核紀錄應有 1 筆 "admin.grant"，操作者 "root@1111.com.tw"、對象 "amy@1111.com.tw"、角色由 "member" 變為 "admin"
    And 稽核紀錄的來源 IP 應為 "198.51.100.23"
    And 稽核紀錄不含任何密碼
    And 應寄給 "amy@1111.com.tw" 一封主旨為 "您已被指派為平台管理員" 的通知信，內文含操作者 "root@1111.com.tw" 與時間
    And 通知信內文不含任何密碼
    And 管理員 "root@1111.com.tw" 的登入仍有效
    When 以指派前的 Token 查詢管理員清單
    Then 回應狀態碼應為 401

  Scenario: 新指派的 admin 不能管理管理員
    Given 管理員 "root@1111.com.tw" 已指派 "amy@1111.com.tw"
    When 管理員 "amy@1111.com.tw" 查詢管理員清單
    Then 回應狀態碼應為 403

  Scenario Outline: 不可指派的對象
    Given 會員 "amy@1111.com.tw" 的狀態改為 "<狀態>"
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And 會員 "amy@1111.com.tw" 的角色應為 "member"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

    Examples:
      | 狀態      |
      | Pending   |
      | Suspended |

  Scenario: 指派不存在的會員
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "ghost@1111.com.tw"
    Then 回應狀態碼應為 404
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-found"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

  Scenario: 指派已經是管理員的會員
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "root@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/already-administrator"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

  # ---- 撤銷 ----

  Scenario: 撤銷管理員
    Given 有管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "second@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 撤銷 "second@1111.com.tw"
    Then 回應狀態碼應為 204
    And 會員 "second@1111.com.tw" 的角色應為 "member"
    And 會員 "second@1111.com.tw" 的 SecurityStamp 應已刷新
    And 會員 "second@1111.com.tw" 的所有 Session 皆已撤銷
    And 兩台裝置的登入皆已失效
    And 稽核紀錄應有 1 筆 "admin.revoke"，操作者 "root@1111.com.tw"、對象 "second@1111.com.tw"、角色由 "admin" 變為 "member"
    And 稽核紀錄不含任何密碼
    And 應寄給 "second@1111.com.tw" 一封主旨為 "您的平台管理員權限已撤銷" 的通知信，內文含操作者 "root@1111.com.tw" 與時間
    And 通知信內文不含任何密碼

  Scenario: 可撤銷停權中的管理員
    Given 有管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "second@1111.com.tw" 的狀態改為 "Suspended"
    When 管理員 "root@1111.com.tw" 查詢管理員清單
    Then 管理員清單應依序為 "root@1111.com.tw、second@1111.com.tw"
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 撤銷 "second@1111.com.tw"
    Then 回應狀態碼應為 204
    And 會員 "second@1111.com.tw" 的角色應為 "member"

  Scenario: 撤銷後手上未過期的 Token 立即失效
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And "second@1111.com.tw" 持有可使用管理員端點的 Token
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 降級 "second@1111.com.tw"
    And 以該 Token 查詢管理員清單
    Then 回應狀態碼應為 401
    When 以該 Token 嘗試指派 "second@1111.com.tw"
    Then 回應狀態碼應為 401
    And 會員 "second@1111.com.tw" 的角色應為 "admin"

  Scenario Outline: 不可撤銷的對象
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 撤銷 "<對象>"
    Then 回應狀態碼應為 <狀態碼>
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/<錯誤>"
    And 會員 "root@1111.com.tw" 的角色應為 "super_admin"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

    Examples:
      | 對象              | 狀態碼 | 錯誤               |
      | root@1111.com.tw  | 409    | cannot-revoke-self |
      | amy@1111.com.tw   | 409    | not-administrator  |
      | ghost@1111.com.tw | 404    | member-not-found   |

  # ---- 重新輸入密碼 ----

  Scenario: 撤銷自己時不比對密碼
    When 管理員 "root@1111.com.tw" 以密碼 "Wrong@pass2026!" 撤銷 "root@1111.com.tw"
    Then 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-revoke-self"
    And 會員 "root@1111.com.tw" 的登入失敗次數應為 0

  Scenario Outline: 密碼錯誤時不做任何變更
    Given 有管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 會員 "<對象>" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    When 管理員 "root@1111.com.tw" 以密碼 "Wrong@pass2026!" <動作> "<對象>"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 兩台裝置的登入仍有效
    And 會員 "root@1111.com.tw" 的登入失敗次數應為 1
    And 會員 "root@1111.com.tw" 應有 1 筆方式為 "reentry" 的失敗登入紀錄
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

    Examples:
      | 動作 | 對象               | 角色   |
      | 指派 | amy@1111.com.tw    | member |
      | 撤銷 | second@1111.com.tw | admin  |

  Scenario: 連續輸錯密碼讓操作者進入退避
    When 管理員 "root@1111.com.tw" 以錯誤密碼指派 "amy@1111.com.tw" 4 次
    And 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "amy@1111.com.tw" 的角色應為 "member"

  Scenario: 密碼錯誤且對象不存在時先回密碼錯誤
    When 管理員 "root@1111.com.tw" 以密碼 "Wrong@pass2026!" 指派 "ghost@1111.com.tw"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"

  Scenario: 沒有密碼的超級管理員需先設定密碼
    Given 有沒有密碼的超級管理員 "social@1111.com.tw"
    When 超級管理員 "social@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-not-set"
    And 會員 "amy@1111.com.tw" 的角色應為 "member"

  Scenario: 未提供密碼
    When 管理員 "root@1111.com.tw" 以密碼 "" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/validation-failed"

  # ---- 限流 ----

  # 登入限流為每 IP＋路徑每分鐘 15 次（公開端點是 5 次）；指派與撤銷路徑不同，各自計算。
  Scenario Outline: 超過嘗試次數時限流
    When 連續 16 次送出<請求>
    Then 前 15 次回應皆不是 429
    And 回應狀態碼應為 429
    And 回應應包含 Retry-After 標頭

    Examples:
      | 請求                 |
      | 指派已是管理員的請求 |
      | 撤銷自己的請求       |

  # ---- 併發與一致性 ----

  # 由測試的另一條連線先持有 administrator-roles 的 advisory lock，確認請求都已在 pg_locks 等待後才放開。
  Scenario: 兩位超級管理員同時互相降級，至少保留一位啟用中
    Given 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 測試持有管理員角色鎖
    When "root@1111.com.tw" 與 "second@1111.com.tw" 送出互相降級
    And 等到 2 個請求在等鎖後放開
    Then 兩個回應應為一個 204 與一個 403
    And 啟用中的超級管理員應只有 1 位
    And 稽核紀錄應有 1 筆

  Scenario: 等鎖期間操作者被撤銷，指派不生效
    Given 測試持有管理員角色鎖
    When 管理員 "root@1111.com.tw" 送出指派 "amy@1111.com.tw"
    And 1 個請求在等鎖時把 "root@1111.com.tw" 改為 admin 後放開
    Then 回應狀態碼應為 403
    And 會員 "amy@1111.com.tw" 的角色應為 "member"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

  Scenario: 併發指派同一會員只成功一次
    When 管理員 "root@1111.com.tw" 同時送出 5 個指派 "amy@1111.com.tw" 的請求
    Then 應只有 1 個回應為 201，其餘為 409
    And 稽核紀錄應有 1 筆

  Scenario Outline: 稽核寫入失敗時整個操作回滾
    Given 有管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 稽核資料表拒絕新增
    And 會員 "<對象>" 已以密碼 "P@ssw0rd2026!" 在兩台裝置登入
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 兩台裝置的登入仍有效
    And 不應寄出任何管理員通知信

    Examples:
      | 動作 | 對象               | 角色   |
      | 指派 | amy@1111.com.tw    | member |
      | 撤銷 | second@1111.com.tw | admin  |

  # #175：只有稽核寫不進去才算稽核未就緒，其他資料庫錯誤照實回 500（四個動作共用同一段程式，以指派代表）。
  Scenario: 指派提交時發生與稽核無關的資料庫錯誤，回傳 500 且整個操作回滾
    Given 會員異動在交易提交時被資料庫拒絕
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 500
    And 會員 "amy@1111.com.tw" 的角色應為 "member"
    And 稽核紀錄應有 0 筆
    And 不應寄出任何管理員通知信

  Scenario: 稽核資料表尚未建立時不做任何變更
    Given 稽核資料表已不存在
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 會員 "amy@1111.com.tw" 的角色應為 "member"
    And 不應寄出任何管理員通知信

  Scenario Outline: 撤銷管理員的密碼錯誤同樣退避，累計達上限即停用
    Given 管理員 "root@1111.com.tw" 已指派 "amy@1111.com.tw"
    When 管理員 "root@1111.com.tw" 以錯誤密碼<操作> "amy@1111.com.tw" 4 次
    And 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <操作> "amy@1111.com.tw"
    Then 回應狀態碼應為 429
    Given "root@1111.com.tw" 帳號累計已連續失敗 99 次
    When 時間經過 5 秒
    And 管理員 "root@1111.com.tw" 以密碼 "Wrong-P@ssw0rd!" <操作> "amy@1111.com.tw"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

    Examples:
      | 操作 |
      | 撤銷 |
