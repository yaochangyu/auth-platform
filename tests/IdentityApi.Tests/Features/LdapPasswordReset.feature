@ldap @identity
Feature: LDAP 員工密碼到期自助重設流程
  身為密碼已超過 180 天到期的內部員工
  我希望透過忘記密碼信箱驗證連結自助重設密碼
  以便在無需管理員介入的情況下恢復帳號存取，同時維持防探測與安全邊界

  # 規格：docs/specs/openldap-integration.md §5.6、§8；issue #125。

  Background:
    Given 初始化整合測試伺服器與自建 OpenLDAP

  Scenario: 到期員工（含 Email 未驗證者）申請忘記密碼時收到重設權杖
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "expired-emp@1111.com.tw"，資料庫鏡像 password_changed_at 為 181 天前
    When 使用者以 Email "expired-emp@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 系統應為該員工寫入一筆尚未使用的重設密碼驗證權杖
    And 系統應為該員工派發重設密碼驗證信

  Scenario Outline: 非可自助重設狀態（未到期、已停權或待驗證）的員工申請忘記密碼時回應一致，且不發權杖
    Given 已存在一名 <狀態描述> 的 LDAP 員工 "<員工 Email>"，資料庫鏡像 password_changed_at 為 <天數> 天前
    When 分別以 "<員工 Email>" 與未註冊的 "<未註冊 Email>" 呼叫忘記密碼 API
    Then 兩者回應狀態碼皆應為 200 且回應內容完全相同
    And 系統不應為 "<員工 Email>" 寫入重設密碼驗證權杖
    And 系統應寄給 "<員工 Email>" 內容為「請洽管理員重設」的通知信

    Examples:
      | 狀態描述  | 員工 Email                | 未註冊 Email               | 天數 |
      | Active    | active-emp@1111.com.tw    | unknown-emp-1@1111.com.tw  | 10   |
      | Suspended | suspended-emp@1111.com.tw | unknown-emp-2@1111.com.tw  | 181  |
      | Pending   | pending-emp@1111.com.tw   | unknown-emp-3@1111.com.tw  | 181  |

  @isolated
  Scenario: OpenLDAP 故障時申請忘記密碼不連 LDAP、不回 503，回應與正常時一致
    Given 已存在一名 Active 的 LDAP 員工 "forgot-down@1111.com.tw"，資料庫鏡像 password_changed_at 為 181 天前
    When OpenLDAP 服務停止（無法連線）
    And 使用者以 Email "forgot-down@1111.com.tw" 呼叫忘記密碼 API
    Then 回應狀態碼應為 200
    And 回應內容與正常帳號申請時完全相同

  Scenario: 到期員工持重設權杖重設密碼成功，不自動登入、清除退避並標記 Email 已驗證
    Given 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "reset-ok@1111.com.tw"，LDAP 密碼為 "OldLd@p2026!" 且回填 pwdChangedTime 為 181 天前（pwdReset 非 TRUE）
    And 該員工已有登入失敗停用與舊 Session
    And 該員工已透過忘記密碼取得重設權杖 "emp-reset-token"
    When 使用者攜帶 "emp-reset-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
    And 回應不應發給 Session Cookie
    And LDAP 中該員工的 pwdReset 應非 TRUE
    And 該員工資料庫的 EmailVerifiedAt 應已寫入，且密碼登入停用與退避已解除
    And 該員工的舊 Session 應已失效
    And 該員工以舊密碼 "OldLd@p2026!" 登入應回應 401
    And 該員工以新密碼 "ResetLd@p2026!" 登入應回應 200

  Scenario: 員工自助重設密碼沿用舊密碼時回 400 password-reused 且權杖未核銷
    Given 已存在一名 Active 的 LDAP 員工 "reset-reuse@1111.com.tw"，LDAP 密碼為 "OldLd@p2026!" 且回填 pwdChangedTime 為 181 天前
    And 該員工已透過忘記密碼取得重設權杖 "reuse-emp-token"
    When 使用者攜帶 "reuse-emp-token" 與舊密碼 "OldLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    When 使用者攜帶 "reuse-emp-token" 與新密碼 "NewReset@2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200

  Scenario Outline: 自助重設條件不符（已被重設、未到期、停用或漂移）時視同權杖無效回 410，且 LDAP 密碼未變
    Given 已存在一名 Active 的 LDAP 員工 "<員工 Email>"，LDAP 密碼為 "OldLd@p2026!" 且回填 pwdChangedTime 為 181 天前
    And 該員工已透過忘記密碼取得重設權杖 "<權杖>"
    When 執行變更："<狀況>"
    And 使用者攜帶 "<權杖>" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"
    And LDAP 中該員工的密碼應仍維持變更前的值

    Examples:
      | 員工 Email                  | 權杖          | 狀況                           |
      | stale-reset@1111.com.tw     | tok-reset     | 管理員已重設使 pwdReset 為 TRUE |
      | stale-fresh@1111.com.tw     | tok-fresh     | 該員工已於平台外改過密碼而未到期 |
      | stale-ldap-susp@1111.com.tw | tok-ldap-susp | LDAP 已寫入 pwdEndTime         |
      | stale-db-susp@1111.com.tw   | tok-db-susp   | 資料庫狀態改為 Suspended       |
      | stale-drift@1111.com.tw     | tok-drift     | 資料庫 ldap_entry_uuid 不符    |

  @isolated
  Scenario: OpenLDAP 故障時持重設權杖重設密碼回 503 且權杖不核銷
    Given 已存在一名 Active 的 LDAP 員工 "reset-503@1111.com.tw"，LDAP 密碼為 "OldLd@p2026!" 且回填 pwdChangedTime 為 181 天前
    And 該員工已透過忘記密碼取得重設權杖 "keep-emp-token"
    When OpenLDAP 服務停止（無法連線）
    And 使用者攜帶 "keep-emp-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    When OpenLDAP 服務恢復正常
    And 使用者再次攜帶 "keep-emp-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200

  # #216：獨立寫入（刻意沒有交易）的稽核。
  Scenario: 持權杖重設密碼時發現條目漂移，權杖視同無效並留下 ldap.drift 稽核
    Given 已存在一名 Active 的 LDAP 員工 "reset-drift@1111.com.tw"，LDAP 密碼為 "OldLd@p2026!" 且回填 pwdChangedTime 為 181 天前
    And 該員工已透過忘記密碼取得重設權杖 "drift-audit-token"
    And 將資料庫中該員工的 ldap_entry_uuid 改為不同的 UUID
    When 使用者攜帶 "drift-audit-token" 與新密碼 "ResetLd@p2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410
    And 該員工應有剛好 1 筆 action 為 "ldap.drift" 的稽核紀錄
