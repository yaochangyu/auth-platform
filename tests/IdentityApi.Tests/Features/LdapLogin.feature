@ldap @identity
Feature: LDAP 員工帳號登入、改密碼與故障行為
  身為使用 OpenLDAP 管理密碼的內部員工
  我希望透過同一個登入頁與密碼管理流程驗證身分
  同時確保密碼政策、退避保護、稽核與故障降級皆符合安全規範

  # 規格：docs/specs/openldap-integration.md §3、§4、§4.1、§5.1、§5.2、§5.3、§5.4、§8；issue #125。
  # 密碼來源依 members.auth_source 分派，不做 LDAP 失敗改驗資料庫的 fallback。

  Background:
    Given 初始化整合測試伺服器與自建 OpenLDAP

  Scenario: 員工以正確 LDAP 密碼登入成功並同步鏡像時間
    Given 已存在一名 Active 的 LDAP 員工 "staff-ok@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 使用者以 Email "staff-ok@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 回應應發給 Session Cookie
    And 該會員資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime

  Scenario: 員工密碼錯誤回傳 401，且共用登入退避與 100 次停用密碼登入
    Given 已存在一名 Active 的 LDAP 員工 "staff-backoff@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 使用者以 Email "staff-backoff@1111.com.tw" 錯誤密碼連續呼叫登入 API 4 次
    Then 第 4 次回應狀態碼應為 401 且包含 Retry-After 標頭
    When 在等待期間以正確密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario: 員工連續失敗達 100 次停用密碼登入
    Given 已存在一名 Active 的 LDAP 員工 "staff-lock100@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該會員已累計連續登入失敗 99 次
    When 使用者以 Email "staff-lock100@1111.com.tw" 錯誤密碼呼叫登入 API
    Then 回應狀態碼應為 401
    When 使用者以 Email "staff-lock100@1111.com.tw" 正確密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

  Scenario: 空白密碼在送往 LDAP 前直接拒絕，不進行匿名 bind
    Given 已存在一名 Active 的 LDAP 員工 "staff-empty@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 使用者以 Email "staff-empty@1111.com.tw" 密碼 "" 呼叫登入 API
    Then 回應狀態碼應為 400 或 401
    And 系統不應對 OpenLDAP 發送 unauthenticated bind

  Scenario: 員工已啟用二階段驗證時，通過 LDAP 密碼後須完成第二步才建立 Session
    Given 已存在一名 Active 的 LDAP 員工 "staff-2fa@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該會員已啟用 Authenticator 第二因子
    When 使用者以 Email "staff-2fa@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 202
    And 回應應帶有 challengeToken 且不發給 Session Cookie
    When 使用者以 challengeToken 與正確 TOTP 驗證碼完成二階段登入
    Then 回應狀態碼應為 200
    And 回應應發給 Session Cookie

  Scenario: 首次登入或重設後（pwdReset=TRUE）須先強制變更密碼
    Given 已存在一名 Active 的 LDAP 員工 "staff-reset@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    When 使用者以 Email "staff-reset@1111.com.tw" 密碼 "Temp@Ldap2026!" 呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 回應應帶有 changeToken 與 details.trigger 為 "reset"
    And 回應不應發給 Session Cookie

  Scenario: LDAP 帳號以 changeToken 強制變更密碼時須提供目前密碼（臨時密碼）
    Given 已存在一名 Active 的 LDAP 員工 "staff-exop@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員另有一個有效的舊 Session 與授權之第三方 Token
    And 該會員以臨時密碼登入並取得 changeToken
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 200
    And 回應應發給 Session Cookie
    And 舊 Session 與第三方 Token 應已失效
    And LDAP 中該員工的 pwdReset 應已清除
    And 該會員以新密碼 "NewLd@p2026!" 登入應回應 200

  Scenario: LDAP 帳號強制變更密碼時未提供 currentPassword 或 currentPassword 錯誤
    Given 已存在一名 Active 的 LDAP 員工 "staff-exop-err@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 不帶 currentPassword 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    When 以 changeToken、錯誤的 currentPassword "Wrong@2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 401

  Scenario: LDAP 帳號強制變更密碼違反 ppolicy 品質或歷史規則時被拒且票證仍可再用
    Given 已存在一名 Active 的 LDAP 員工 "staff-ppolicy@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與僅含全形標點的新密碼 "NewLdap2026！" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與臨時密碼相同的 "Temp@Ldap2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與合規新密碼 "ValidLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 200

  Scenario: 同一 changeToken 並行送出多次變更請求時只成功一次
    Given 已存在一名 Active 的 LDAP 員工 "staff-race@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 以同一 changeToken 與 currentPassword "Temp@Ldap2026!" 同時送出 5 次不同的合規新密碼
    Then 應恰好 1 次回應 200，其餘回應 401

  Scenario: 員工密碼到期（> 180 天、寬限 0）時登入回一般 401 不透露已到期；到期前 14 天內回傳到期時間
    Given 已存在一名 Active 的 LDAP 員工 "staff-warn@1111.com.tw"，LDAP 密碼於 170 天前設定
    When 使用者以 Email "staff-warn@1111.com.tw" 正確密碼呼叫登入 API
    Then 回應狀態碼應為 200
    And 回應的 passwordExpiresAt 應為設定時間加 180 天
    Given 已存在一名 Active 的 LDAP 員工 "staff-expired@1111.com.tw"，LDAP 密碼於 181 天前設定
    When 使用者以 Email "staff-expired@1111.com.tw" 正確密碼呼叫登入 API
    Then 回應狀態碼應為 401
    And 回應不應帶有 changeToken

  Scenario: 停用中的員工帳號在 LDAP 有 pwdEndTime 時登入回一般 401；僅資料庫停權時回 403
    Given 已存在一名 Suspended 的 LDAP 員工 "staff-susp-ldap@1111.com.tw"，LDAP 已設定 pwdEndTime
    When 使用者以 Email "staff-susp-ldap@1111.com.tw" 正確密碼呼叫登入 API
    Then 回應狀態碼應為 401
    Given 已存在一名 Suspended 的 LDAP 員工 "staff-susp-db@1111.com.tw"，LDAP 尚未設定 pwdEndTime
    When 使用者以 Email "staff-susp-db@1111.com.tw" 正確密碼呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-suspended"

  Scenario: 員工未到期時可主動變更密碼；鏡像已到期時敏感操作直接回 403 不連 LDAP
    Given 已存在一名 Active 的 LDAP 員工 "staff-chg@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie，另有另一台裝置的有效 Session
    When 該員工呼叫 PUT /api/v1/member/password，目前密碼為 "Ld@pPass2026!"、新密碼為 "ChgLd@p2026!"
    Then 回應狀態碼應為 200
    And 其他裝置的 Session 應已失效，目前裝置維持登入
    Given 該員工資料庫鏡像的 password_changed_at 已超過 180 天
    When 該員工呼叫 PUT /api/v1/member/password，目前密碼為 "ChgLd@p2026!"、新密碼為 "ChgLd@p2027!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 系統不應對 OpenLDAP 發送 bind，且不計入失敗次數

  Scenario: LDAP 條目的 entryUUID 與資料庫不一致（漂移）時拒絕登入並記錄 ldap.drift
    Given 已存在一名 Active 的 LDAP 員工 "staff-drift@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And OpenLDAP 中該員工的 entryUUID 與資料庫 ldap_entry_uuid 不符
    When 使用者以 Email "staff-drift@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 系統應寫入 action 為 "ldap.drift" 的稽核紀錄

  Scenario: OpenLDAP 故障時，員工登入與改密碼回 503 且不計失敗；資料庫帳號與已登入者不受影響
    Given 已存在一名 Active 的 LDAP 員工 "staff-down@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 已存在一名 Active 的一般資料庫會員 "db-ok@1111.com.tw"，密碼為 "Db@Pass2026!"
    And 該員工已有一個登入中的 Session
    When OpenLDAP 服務停止（無法連線）
    And 使用者以員工 Email "staff-down@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 該員工的失敗次數不應增加且不寫登入失敗稽核
    When 使用者以資料庫會員 Email "db-ok@1111.com.tw" 密碼 "Db@Pass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    When 使用者以未註冊 Email "nobody@1111.com.tw" 密碼 "Any@Pass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    When 該員工以既有的 Session Cookie 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200

  Scenario: 寫入順序保護：稽核表異常不寫 LDAP；LDAP 寫入失敗時資料庫交易回復
    Given 已存在一名 Active 的 LDAP 員工 "staff-order@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie
    When 稽核紀錄資料表無法寫入時，該員工呼叫 PUT /api/v1/member/password
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And LDAP 中該員工的密碼仍為 "Ld@pPass2026!"
    When 稽核表正常但 OpenLDAP 寫入失敗時，該員工呼叫 PUT /api/v1/member/password
    Then 回應狀態碼應為 503
    And 資料庫不應寫入密碼變更稽核紀錄，且既有 Session 仍有效

  Scenario: 併發壓力下（LDAP_OPT_RESTART）員工登入不發生訊號中斷失敗
    Given 已存在 20 名 Active 的 LDAP 員工，LDAP 密碼皆為 "Ld@pPass2026!"
    When 在產生子行程訊號的環境下同時送出 50 次員工登入請求
    Then 所有 50 次請求皆應回傳 200

  Scenario: LDAP 連線後停止回應時，由應用程式自設期限逾時回 503 且不提前 Dispose 連線
    Given 已存在一名 Active 的 LDAP 員工 "staff-hang@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And OpenLDAP 模擬在 bind 過程中停止回應超過應用程式設定的期限
    When 使用者以 Email "staff-hang@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 應用程式應在設定期限內返回，且在底層呼叫返回前未提前 Dispose 該 LDAP 連線
