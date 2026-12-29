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
    Given 已存在一名 Active 的 LDAP 員工 "staff-ok@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!" 且資料庫鏡像為 null
    When 使用者以 Email "staff-ok@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 回應應發給 Session Cookie
    And 該會員資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime

  Scenario: 登入時發現 LDAP 的 pwdChangedTime 比資料庫鏡像新，補撤銷舊 Session 與 Token 並記錄 ldap.drift
    Given 已存在一名 Active 的 LDAP 員工 "staff-newer@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已有一個有效的舊 Session 與授權之第三方 Token
    And 該員工在平台外更新了 LDAP 密碼為 "External@2026!" 使 pwdChangedTime 比資料庫鏡像新
    When 使用者以 Email "staff-newer@1111.com.tw" 密碼 "External@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 舊 Session 與第三方 Token 應已失效
    And 該員工資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime
    And 系統應寫入 action 為 "ldap.drift" 的稽核紀錄

  Scenario: 員工密碼錯誤回傳 401，且共用登入退避
    Given 已存在一名 Active 的 LDAP 員工 "staff-backoff@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 使用者以 Email "staff-backoff@1111.com.tw" 錯誤密碼連續呼叫登入 API 4 次
    Then 第 4 次回應狀態碼應為 401 且包含 Retry-After 標頭
    When 在等待期間以正確密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"

  Scenario: 員工第 100 次失敗當次即停用密碼登入並回傳 403，通知信寫請洽管理員
    Given 已存在一名 Active 的 LDAP 員工 "staff-lock100@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該會員已累計連續登入失敗 99 次
    When 使用者以 Email "staff-lock100@1111.com.tw" 錯誤密碼呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"
    And 系統寄給 "staff-lock100@1111.com.tw" 的停用通知信應包含「請洽管理員」且不應包含「忘記密碼」
    When 使用者以 Email "staff-lock100@1111.com.tw" 正確密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

  Scenario: 空白密碼在送往 LDAP 前直接拒絕，不進行匿名 bind
    Given 已存在一名 Active 的 LDAP 員工 "staff-empty@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 透過計數代理連接 OpenLDAP
    When 使用者以 Email "staff-empty@1111.com.tw" 密碼 "" 呼叫登入 API
    Then 回應狀態碼應為 400
    And 系統不應對 OpenLDAP 發送 unauthenticated bind
    Given 該員工已登入並持有 Session Cookie 且已綁定 "google" 社群身分
    When 該員工不帶密碼呼叫 DELETE /api/v1/member/social-identities/google
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 系統不應對 OpenLDAP 發送 unauthenticated bind

  Scenario: 員工已啟用二階段驗證時，通過 LDAP 密碼後須完成第二步才建立 Session
    Given 已存在一名 Active 的 LDAP 員工 "staff-2fa@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已啟用 Authenticator 第二因子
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

  @isolated
  Scenario: 已啟用二階段驗證且 pwdReset=TRUE 的員工，第二步不連 LDAP 仍回 403 password-expired
    Given 已存在一名 Active 的 LDAP 員工 "staff-2fa-reset@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該員工已啟用 Authenticator 第二因子
    When 使用者以 Email "staff-2fa-reset@1111.com.tw" 密碼 "Temp@Ldap2026!" 呼叫登入 API
    Then 回應狀態碼應為 202
    And 回應應帶有 challengeToken 且不發給 Session Cookie
    When OpenLDAP 服務停止（無法連線）
    And 使用者以 challengeToken 與正確 TOTP 驗證碼完成二階段登入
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
    And 該會員的到期密碼 advisory lock 應已釋放
    And 回應應發給 Session Cookie
    And 舊 Session 與第三方 Token 應已失效
    And LDAP 中該員工的 pwdReset 應已清除
    And 該員工應有 1 筆 action 為 "member.password_change" 且 details.authSource 為 "ldap" 的稽核紀錄
    And 該會員以新密碼 "NewLd@p2026!" 登入應回應 200

  Scenario: LDAP 帳號強制變更密碼時未提供 currentPassword 或 currentPassword 錯誤
    Given 已存在一名 Active 的 LDAP 員工 "staff-exop-err@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 不帶 currentPassword 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    When 以 changeToken、錯誤的 currentPassword "Wrong@2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員的失敗次數應增加 1 次
    And 該會員的到期密碼 advisory lock 應已釋放
    When 以同一 changeToken、正確的 currentPassword "Temp@Ldap2026!" 與新密碼 "ValidLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 200
    And 該會員的到期密碼 advisory lock 應已釋放

  Scenario: LDAP 帳號強制變更密碼強度不足或沿用目前密碼時被拒且票證仍可再用
    Given 已存在一名 Active 的 LDAP 員工 "staff-ppolicy@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與強度不足的新密碼 "weak" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    And 該會員的到期密碼 advisory lock 應已釋放
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與臨時密碼相同的 "Temp@Ldap2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    And 該會員的到期密碼 advisory lock 應已釋放
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與合規新密碼 "ValidLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 200
    And 該會員的到期密碼 advisory lock 應已釋放

  Scenario: 同一 changeToken 並行送出多次變更請求時只成功一次
    Given 已存在一名 Active 的 LDAP 員工 "staff-race@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 以同一 changeToken 與 currentPassword "Temp@Ldap2026!" 同時送出 5 次不同的合規新密碼
    Then 應恰好 1 次回應 200，其餘 4 次回應 401 且錯誤類型皆為 "https://auth.1111.com.tw/errors/password-change-token-invalid"
    And 該會員的失敗次數應為 0 次
    And 僅成功的那組新密碼能登入成功
    And 該會員的到期密碼 advisory lock 應已釋放

  Scenario: 直接呼叫到期密碼變更成功後 advisory lock 已釋放
    Given 已存在一名 Active 的 LDAP 員工 "staff-lock-ok@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 直接以 changeToken、currentPassword "Temp@Ldap2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更處理器
    Then 該會員的到期密碼 advisory lock 應已釋放

  Scenario: 到期密碼變更中途取消請求後 advisory lock 仍已釋放
    Given 已存在一名 Active 的 LDAP 員工 "staff-lock-cancel@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該會員以臨時密碼登入並取得 changeToken
    When 直接以 changeToken、currentPassword "Temp@Ldap2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更處理器並於寫入 LDAP 時取消請求
    Then 該會員的到期密碼 advisory lock 應已釋放

  Scenario: 員工密碼到期（> 180 天、寬限 0）時登入回一般 401 不透露已到期；到期前 14 天內回傳到期時間
    Given 已存在一名 Active 的 LDAP 員工 "staff-warn@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!" 且回填 pwdChangedTime 為 170 天前
    When 使用者以 Email "staff-warn@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 回應的 passwordExpiresAt 應為 LDAP 設定時間加 180 天
    Given 已存在一名 Active 的 LDAP 員工 "staff-expired@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"（已確認可 bind）且回填 pwdChangedTime 為 181 天前
    When 使用者以 Email "staff-expired@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員的失敗次數應增加 1 次
    And 回應不應帶有 changeToken

  Scenario: 停用中的員工帳號在 LDAP 有 pwdEndTime 時登入回一般 401；僅資料庫停權時回 403
    Given 已存在一名 Active 的 LDAP 員工 "staff-susp-ldap@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"（已確認可 bind）
    And 將 "staff-susp-ldap@1111.com.tw" 設為資料庫 Suspended 且 LDAP 已設定 pwdEndTime
    When 使用者以 Email "staff-susp-ldap@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員的失敗次數應增加 1 次
    Given 已存在一名 Active 的 LDAP 員工 "staff-susp-db@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"（已確認可 bind）
    And 僅將 "staff-susp-db@1111.com.tw" 的資料庫設為 Suspended（LDAP 尚未設定 pwdEndTime）
    When 使用者以 Email "staff-susp-db@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-suspended"

  @isolated
  Scenario: 員工未到期時可主動變更密碼；鏡像已到期時敏感操作不連 LDAP 直接回 403，且狀態查詢與授權導向正確
    Given 已存在一名 Active 的 LDAP 員工 "staff-chg@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie，另有另一台裝置的有效 Session
    When 該員工呼叫 PUT /api/v1/member/password，目前密碼為 "Ld@pPass2026!"、新密碼為 "ChgLd@p2026!"
    Then 回應狀態碼應為 200
    And 其他裝置的 Session 應已失效，目前裝置維持登入
    And 該員工應有 1 筆 action 為 "member.password_change" 且 details.authSource 為 "ldap" 的稽核紀錄
    Given 該員工資料庫鏡像的 password_changed_at 已超過 180 天
    When OpenLDAP 服務停止（無法連線）
    And 該員工呼叫 GET /api/v1/member/password/status
    Then 回應狀態碼應為 200 且 expired 與 changeRequired 皆為 true
    When 該員工呼叫 GET /connect/authorize
    Then 應 302 導向會員中心到期密碼頁
    When 該員工呼叫 PUT /api/v1/member/password，目前密碼為 "ChgLd@p2026!"、新密碼為 "ChgLd@p2027!"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 該會員的失敗次數不應增加

  Scenario: LDAP 條目的 entryUUID 與資料庫不一致（漂移）時拒絕登入並提交 ldap.drift 稽核
    Given 已存在一名 Active 的 LDAP 員工 "staff-drift@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"（已確認可 bind）
    And 將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID
    When 使用者以 Email "staff-drift@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員的失敗次數應增加 1 次
    And 系統應寫入且提交 action 為 "ldap.drift" 的稽核紀錄

  @isolated
  Scenario Outline: LDAP 無法使用（停止、服務帳號密碼錯、密碼檔不存在、未設定 Ldap__Url）時員工操作回 503 且不計失敗
    Given 已存在一名 Active 的 LDAP 員工 "staff-down@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 已存在一名 Active 的一般資料庫會員 "db-ok@1111.com.tw"，密碼為 "Db@Pass2026!"
    And 該員工已有一個登入中的 Session 與有效的 changeToken
    When OpenLDAP 發生 "<故障情況>"
    And 使用者以員工 Email "staff-down@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 該員工的失敗次數不應增加且不寫登入失敗稽核
    When 該員工呼叫 PUT /api/v1/member/password，目前密碼為 "Ld@pPass2026!"、新密碼為 "ChgLd@p2026!"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    When 使用者以該員工的 changeToken、currentPassword "Ld@pPass2026!" 與新密碼 "ChgLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 該會員的到期密碼 advisory lock 應已釋放
    When 使用者以資料庫會員 Email "db-ok@1111.com.tw" 密碼 "Db@Pass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    When 使用者以未註冊 Email "nobody@1111.com.tw" 密碼 "Any@Pass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    When 該員工以既有的 Session Cookie 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200

    Examples:
      | 故障情況             |
      | 服務停止（無法連線） |
      | 服務帳號密碼錯誤     |
      | 服務帳號密碼檔不存在 |
      | 未設定 Ldap__Url     |

  @isolated
  @isolated-db
  Scenario: 寫入順序保護：稽核表異常不寫 LDAP；LDAP 唯讀寫入失敗時資料庫交易回復
    Given 已存在一名 Active 的 LDAP 員工 "staff-order@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie，且另有另一台裝置的有效 Session
    When 稽核紀錄資料表無法寫入時，該員工呼叫 PUT /api/v1/member/password
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And LDAP 中該員工的密碼仍為 "Ld@pPass2026!"
    When 稽核表正常但 OpenLDAP 設為 olcReadOnly=TRUE（bind 成功但寫入失敗）時，該員工呼叫 PUT /api/v1/member/password
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 資料庫不應寫入密碼變更稽核紀錄，另一台裝置的 Session 仍有效且戳記與鏡像未變

  @isolated
  Scenario: 獨立行程的 identity-api 在第一次登入後已設定 LDAP_OPT_RESTART 為 on，且分散 IP 併發登入皆成功
    Given 在未載入 LdapProbe 的獨立行程啟動 identity-api 並連接自建 OpenLDAP
    And 已存在 20 名 Active 的 LDAP 員工，LDAP 密碼皆為 "Ld@pPass2026!"
    When 任一名員工完成一次登入
    Then 該行程內 libldap 的全域選項 LDAP_OPT_RESTART 應為 on
    When 在產生子行程訊號的環境下以分散來源 IP 同時送出 50 次員工登入請求
    Then 所有 50 次請求皆應回傳 200

  @isolated
  Scenario: LDAP 在 bind 完成後停止回應時，由應用程式自設期限逾時回 503 且行程維持健康
    Given 已存在一名 Active 的 LDAP 員工 "staff-hang@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 測試行程未設定 LDAPNETWORK_TIMEOUT，且經由會在 TLS 與 bind 完成後停止轉送的 TCP 代理連接 OpenLDAP
    When 使用者以 Email "staff-hang@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 應用程式應在設定期限內返回
    When TCP 代理恢復正常轉送並再次以 Email "staff-hang@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 先前逾時的 LDAP 連線應已完成關閉

  # #183：bind 走同步呼叫，不受 LdapConnection.Timeout 限制；伺服器一直不回應時，背景執行緒與連線仍須自行釋放。
  @isolated
  Scenario: LDAP 對 bind 一直不回應時，逾時後背景連線自行釋放
    Given 已存在一名 Active 的 LDAP 員工 "staff-blackhole@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 測試行程未設定 LDAPTIMEOUT，且經由收到 BindRequest 後永不回應的 TCP 代理連接 OpenLDAP
    When 使用者以 Email "staff-blackhole@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 應用程式應在設定期限內返回
    And 代理應停在第一條連線的 bind
    And 先前逾時的 LDAP 連線應已完成關閉

  # #183：健康檢查的 bind 不經登入路徑；卡住時下一次檢查會一直被擋，LDAP 恢復後仍須回到 Healthy。
  @isolated
  Scenario: LDAP 對 bind 一直不回應後恢復時，健康檢查回到 Healthy
    Given 測試行程未設定 LDAPTIMEOUT，且經由收到 BindRequest 後永不回應的 TCP 代理連接 OpenLDAP
    When 使用者呼叫 GET /health 端點
    Then 回應內容的 checks 應包含名稱為 "OpenLDAP" 且 status 為 "Unhealthy" 的檢測項目
    And 代理應停在第一條連線的 bind
    When 等待 5 秒後 TCP 代理恢復轉送新連線
    And 使用者呼叫 GET /health 端點
    Then 回應內容的 checks 應包含名稱為 "OpenLDAP" 且 status 為 "Healthy" 的檢測項目

  Scenario: 送出 LDAP 改密碼後用戶端立即斷線（取消請求），LDAP 密碼與資料庫交易仍須雙邊提交
    Given 已存在一名 Active 的 LDAP 員工 "staff-cancel@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 送出 LDAP 改密碼為 "NewCancel@2026!" 後立即取消請求的 CancellationToken
    Then LDAP 中該員工的密碼應為 "NewCancel@2026!"
    And 系統應寫入且提交 action 為 "member.password_change" 的稽核紀錄

  Scenario: LDAP 改密碼成功但讀回 pwdChangedTime 失敗時，資料庫仍須提交且鏡像不為 null
    Given 已存在一名 Active 的 LDAP 員工 "staff-readback-fail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 寫入成功但讀回 pwdChangedTime 失敗時執行改密碼為 "ReadbackFail@2026!"
    Then LDAP 中該員工的密碼應為 "ReadbackFail@2026!"
    And 該員工資料庫的 password_changed_at 應已寫入且稽核紀錄已提交

  Scenario: LDAP 來源的管理員撤銷回 employee，升為 super_admin 回 409 employee-account-not-allowed
    Given 已存在一名 Active 的 LDAP 員工管理員 "ldap-admin@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員嘗試將 "ldap-admin@1111.com.tw" 升為 super_admin
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/employee-account-not-allowed"
    When 超級管理員撤銷 "ldap-admin@1111.com.tw" 的管理員權限
    Then 回應狀態碼應為 204
    And "ldap-admin@1111.com.tw" 在資料庫中的 role 應為 "employee"

  Scenario: LDAP 管理員操作停權時，目錄無法使用回 503，密碼已到期回 403
    Given 已存在一名 Active 的 LDAP 員工管理員 "ldap-op-admin@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 已存在一名 Active 的一般資料庫會員 "target-susp@1111.com.tw"
    When LDAP 管理員 "ldap-op-admin@1111.com.tw" 在目錄無法使用時停權 "target-susp@1111.com.tw"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    When LDAP 管理員 "ldap-op-admin@1111.com.tw" 在密碼鏡像已到期時停權 "target-susp@1111.com.tw"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

  Scenario: 個人資料 API 回傳 authSource 供前端區分員工與一般帳號
    Given 已存在一名 Active 的 LDAP 員工 "staff-profile@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 已存在一名 Active 的一般資料庫會員 "db-profile@1111.com.tw"，密碼為 "Db@Pass2026!"
    When 使用者以 Email "staff-profile@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    And 該會員以目前 Session 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 回應欄位的 authSource 應為 "ldap"
    When 使用者以資料庫會員 Email "db-profile@1111.com.tw" 密碼 "Db@Pass2026!" 呼叫登入 API
    And 該會員以目前 Session 呼叫 GET /api/v1/member/profile
    Then 回應狀態碼應為 200
    And 回應欄位的 authSource 應為 "database"

  @isolated
  @isolated-db
  Scenario: 登入時同步平台外密碼變更但稽核寫入失敗回 503 且鏡像與撤銷皆不變，恢復後再次登入只補記 1 筆
    Given 已存在一名 Active 的 LDAP 員工 "staff-sync-audit-login@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已有一個有效的舊 Session 與授權之第三方 Token
    And 該員工在平台外更新了 LDAP 密碼為 "External@2026!" 使 pwdChangedTime 比資料庫鏡像新
    When 稽核紀錄資料表無法寫入時，使用者以 Email "staff-sync-audit-login@1111.com.tw" 密碼 "External@2026!" 呼叫登入 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 該員工資料庫的鏡像時間、SecurityStamp、舊 Session 與第三方 Token 皆應未變
    When 使用者以 Email "staff-sync-audit-login@1111.com.tw" 密碼 "External@2026!" 呼叫登入 API
    Then 回應狀態碼應為 200
    And 舊 Session 與第三方 Token 應已失效
    And 該員工資料庫的 password_changed_at 應已同步為 LDAP 的 pwdChangedTime
    And 該員工應有剛好 1 筆 action 為 "ldap.drift" 的稽核紀錄

  @isolated
  @isolated-db
  Scenario: 重新輸入密碼時同步平台外密碼變更但稽核寫入失敗回 503 且鏡像與撤銷皆不變
    Given 已存在一名 Active 的 LDAP 員工 "staff-sync-audit-reentry@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie
    And 該員工已有一個有效的舊 Session 與授權之第三方 Token
    And 該員工在平台外更新了 LDAP 密碼為 "External@2026!" 使 pwdChangedTime 比資料庫鏡像新
    When 稽核紀錄資料表無法寫入時，該員工以密碼 "External@2026!" 呼叫 POST /api/v1/member/sessions/logout-all
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 該員工資料庫的鏡像時間、SecurityStamp、舊 Session 與第三方 Token 皆應未變

  # ---- #216：獨立寫入（刻意沒有交易）的稽核 ----

  Scenario: 重新輸入密碼時發現條目漂移，拒絕操作並留下 ldap.drift 稽核
    Given 已存在一名 Active 的 LDAP 員工 "staff-drift-reentry@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工已登入並持有 Session Cookie
    And 將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID
    When 該員工以密碼 "Ld@pPass2026!" 呼叫 POST /api/v1/member/sessions/logout-all
    Then 回應狀態碼應為 401
    And 該會員的失敗次數應增加 1 次
    And 該員工應有剛好 1 筆 action 為 "ldap.drift" 的稽核紀錄

  Scenario: 到期密碼變更時發現條目漂移，拒絕變更並留下 ldap.drift 稽核
    Given 已存在一名 Active 的 LDAP 員工 "staff-drift-expired@1111.com.tw"，臨時密碼為 "Temp@Ldap2026!" 且 pwdReset 為 TRUE
    And 該員工以臨時密碼登入並取得 changeToken
    And 將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID
    When 以 changeToken、currentPassword "Temp@Ldap2026!" 與新密碼 "NewLd@p2026!" 呼叫到期密碼變更 API
    Then 回應狀態碼應為 401
    And 該會員的失敗次數應增加 1 次
    And 該員工應有剛好 1 筆 action 為 "ldap.drift" 的稽核紀錄

  @isolated
  @isolated-db
  Scenario: 登入發現條目漂移但稽核寫不進去時，回應不變且只記一筆錯誤日誌
    Given 已存在一名 Active 的 LDAP 員工 "staff-drift-noaudit@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID
    When 稽核紀錄資料表無法寫入時，使用者以 Email "staff-drift-noaudit@1111.com.tw" 密碼 "Ld@pPass2026!" 呼叫登入 API
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 該會員的失敗次數應增加 1 次
    And 該員工應有剛好 0 筆 action 為 "ldap.drift" 的稽核紀錄
    And 應有剛好 1 筆獨立稽核寫入失敗的錯誤日誌
