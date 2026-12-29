@ldap @ldap-create-employee
Feature: super_admin 建立員工帳號與作廢佔用的 Email
  身為平台超級管理員（super_admin）
  我希望能在後台建立以 OpenLDAP 管理密碼的員工帳號，並在公司 Email 被未驗證的一般帳號佔用時於同一交易內作廢其 Email
  以便員工順利啟用公司帳號，同時確保 LDAP 與資料庫寫入不留半套且全程留有稽核紀錄

  # #127；規格 docs/specs/openldap-integration.md §5.1、§5.5、§5.12、§6；ADR-0017、ADR-0018。
  # 「超級管理員 X」＝ role=super_admin、Active、已啟用二階段驗證。
  # 回應臨時密碼僅顯示一次，標頭須含 Cache-Control: no-store，不落資料庫、日誌、稽核或信件。

  Background:
    Given 全新資料庫上啟動的測試伺服器並連接自建 OpenLDAP
    And 測試伺服器已建立超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  # ---- 存取控制 ----

  Scenario Outline: 非啟用中且已啟用二階段驗證的 super_admin 無法建立員工帳號
    When 以 <呼叫者> 呼叫建立員工帳號端點，Email 為 "newstaff@1111.com.tw"
    Then 回應狀態碼應為 <狀態碼>
    And 回應應為 Problem Details
    And 資料庫不應存在 Email 為 "newstaff@1111.com.tw" 的會員
    And OpenLDAP 不應存在 mail 為 "newstaff@1111.com.tw" 的條目
    And 稽核紀錄不應有 "member.ldap_create"

    Examples:
      | 呼叫者                             | 狀態碼 |
      | 未帶任何憑證                       | 401    |
      | 超級管理員的 Session Cookie        | 401    |
      | 一般會員的 Access Token            | 403    |
      | employee 的 Access Token           | 403    |
      | admin 的 Access Token              | 403    |
      | 未啟用二階段驗證的超級管理員 Token | 403    |
      | 缺少 admin_api 範疇的超級管理員    | 403    |
      | 沒有 sid 的超級管理員 Token        | 403    |

  # ---- 目前密碼驗證與參數檢核 ----

  Scenario: 目前密碼錯誤時拒絕建立，且不寫入 LDAP 或稽核
    When 超級管理員 "root@1111.com.tw" 以錯誤密碼 "Wrong@2026!" 建立員工 "staff1@1111.com.tw"，顯示名稱 "員工一號"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-current-password"
    And 資料庫不應存在 Email 為 "staff1@1111.com.tw" 的會員
    And OpenLDAP 不應存在 mail 為 "staff1@1111.com.tw" 的條目
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario Outline: 註冊、變更 Email 與建立員工帳號皆拒收 @void.invalid 網域（不分大小寫）
    When <操作> 使用保留網域 Email "<保留Email>"
    Then 回應狀態碼應為 400
    And 驗證錯誤應包含欄位 "<欄位>"

    Examples:
      | 操作         | 保留Email            | 欄位     |
      | 訪客註冊     | someone@void.invalid | email    |
      | 訪客註冊     | someone@VOID.INVALID | email    |
      | 已登入改信箱 | someone@void.invalid | newEmail |
      | 建立員工帳號 | someone@void.invalid | email    |

  Scenario: 社群補填拒收 @void.invalid 網域
    When 社群補填 使用保留網域 Email "someone@void.invalid"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-email"

  Scenario: 社群提供者直接回傳 @void.invalid 時不應直接建立帳號，應導向補填 Email 流程
    When 假 Google 提供者回傳保留網域 Email "idp@void.invalid" 進行登入
    Then 資料庫不應存在 Email 為 "idp@void.invalid" 的會員
    And 應導向社群補填 Email 流程

  # ---- 成功建立員工帳號 ----

  Scenario: super_admin 成功建立員工帳號，臨時密碼僅回傳一次且可於首次登入強制改密碼
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "new.staff@1111.com.tw"，顯示名稱 "王小明"
    Then 回應狀態碼應為 201
    And 回應標頭應包含 Cache-Control "no-store"
    And 回應的員工資料應為 Active、role "employee" 且含非空臨時密碼
    And 資料庫中 "new.staff@1111.com.tw" 應為 Active、role "employee"、auth_source "ldap"、EmailVerifiedAt 為空、已記錄 LdapEntryUuid 且 PasswordChangedAt 不為空
    And OpenLDAP 中 "new.staff@1111.com.tw" 條目的 entryUUID 應與資料庫一致且 pwdReset 為 TRUE
    And 應有 1 筆 "member.ldap_create" 稽核紀錄，操作者為 "root@1111.com.tw"、對象為 "new.staff@1111.com.tw"，details 含 authSource "ldap" 且不含密碼
    And 寄信佇列與應用程式日誌皆不應包含臨時密碼與目前密碼
    When 以 "new.staff@1111.com.tw" 與回傳的臨時密碼呼叫登入 API
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

  # ---- Email 唯一與佔用者處理（§5.5、§5.12） ----

  Scenario: 與既有員工帳號不分大小寫重複時回傳 409（不附佔用者欄位），且不可作廢
    Given 已存在一名 Active 的 LDAP 員工 "dup.staff@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "DUP.STAFF@1111.COM.TW"，顯示名稱 "重複員工"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And 409 回應不應包含佔用者欄位
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "DUP.STAFF@1111.COM.TW"，顯示名稱 "重複員工" 並指定作廢該員工
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: 公司 Email 被已驗證的一般帳號佔用時回傳 409 佔用者資訊，且不可指定作廢
    Given 資料庫存在已驗證一般帳號 "taken.verified@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "taken.verified@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And 409 回應應包含佔用者 "taken.verified@1111.com.tw" 的 memberId、memberStatus "Active"、role "member" 與 emailVerified true
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "taken.verified@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 會員 "taken.verified@1111.com.tw" 的 Email 應仍為 "taken.verified@1111.com.tw"
    And OpenLDAP 不應存在 mail 為 "taken.verified@1111.com.tw" 的條目

  Scenario Outline: 公司 Email 被管理員帳號佔用時回傳 409，且不可作廢
    Given 資料庫存在未驗證的 <管理者角色> 帳號 "taken.admin@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "taken.admin@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "taken.admin@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 會員 "taken.admin@1111.com.tw" 的 Email 應仍為 "taken.admin@1111.com.tw"

    Examples:
      | 管理者角色  |
      | admin       |
      | super_admin |

  Scenario: 指定作廢對象與本次申請 Email 不符或無衝突時回傳 409 cannot-void-email，且不影響任何帳號
    Given 資料庫存在 Pending 未驗證一般帳號 "other.pending@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 資料庫存在 Pending 未驗證一般帳號 "target.pending@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "target.pending@1111.com.tw"，顯示名稱 "新員工" 並指定作廢 "other.pending@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 會員 "other.pending@1111.com.tw" 的 Email 應仍為 "other.pending@1111.com.tw"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "free.email@1111.com.tw"，顯示名稱 "新員工" 並指定作廢 "other.pending@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 會員 "other.pending@1111.com.tw" 的 Email 應仍為 "other.pending@1111.com.tw"
    And OpenLDAP 不應存在 mail 為 "free.email@1111.com.tw" 的條目

  Scenario: 公司 Email 被 Pending 未驗證一般帳號佔用時，可於同一交易作廢其 Email 並建立員工（不停權）
    Given 資料庫存在 Pending 未驗證一般帳號 "pending.user@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 該佔用者另有未用的 Email 驗證碼與信任裝置
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "pending.user@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And 409 回應應包含佔用者 "pending.user@1111.com.tw" 的 memberId、memberStatus "Pending"、role "member" 與 emailVerified false
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "pending.user@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 201
    And 該佔用者的 Email 應變為 "<id>@void.invalid" 且狀態仍為 "Pending"
    And 該佔用者的 SecurityStamp 應已刷新且未用驗證權杖、Email 驗證碼與信任裝置皆已作廢
    And 持該佔用者舊驗證權杖呼叫驗證 Email API 應失敗（410 verification-token-expired）
    And 應有 1 筆 "member.email_void" 稽核紀錄，操作者為 "root@1111.com.tw"、對象為該佔用者且 details 含原 Email "pending.user@1111.com.tw"、authSource "database" 與 reason "employee_create"
    And 應有 1 筆 "member.ldap_create" 稽核紀錄，操作者為 "root@1111.com.tw"、對象為 "pending.user@1111.com.tw"，details 含 authSource "ldap" 且不含密碼
    And 寄信佇列不應存在寄給 "pending.user@1111.com.tw" 的作廢通知信

  Scenario: 公司 Email 被僅社群登入且未驗證 Email 的 Active 帳號佔用時，作廢後仍可社群登入且不停權
    Given 資料庫存在僅 Google 社群登入且未驗證 Email 的 Active 帳號 "social.unverified@1111.com.tw"
    And 該佔用者持有有效 Session 與授權之第三方 Access Token
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "social.unverified@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 201
    And 該佔用者的 Email 應變為 "<id>@void.invalid" 且狀態仍為 "Active"
    And 該佔用者原有的 Session 與第三方授權／Token 應已撤銷
    And 該佔用者仍可使用 Google 社群登入原帳號，且 profile 顯示 "<id>@void.invalid" 與未驗證

  Scenario: 佔用者已先完成驗證時，作廢並建立回傳 409 且不建立員工
    Given 資料庫存在 Pending 未驗證一般帳號 "race.user@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 管理員已取得該佔用者的 memberId 準備作廢
    When 該佔用者搶先完成 Email 驗證
    And 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "race.user@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/cannot-void-email"
    And 會員 "race.user@1111.com.tw" 的 Email 應仍為 "race.user@1111.com.tw"
    And OpenLDAP 不應存在 mail 為 "race.user@1111.com.tw" 的條目
    And 稽核紀錄不應有 "member.email_void"
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: 驗證等待期間員工信箱被作廢，等待結束後驗證失敗且未驗證時間為空
    Given 資料庫存在未驗證的 LDAP 員工 "lock.race@1111.com.tw" 並持有員工驗證權杖
    When 測試交易鎖定該佔用者資料列並送出 Email 驗證請求等待鎖釋放
    And 測試交易將該佔用者作廢為 "<id>@void.invalid" 並標記權杖已使用後提交
    Then 等待中的 Email 驗證請求應失敗
    And 該佔用者的 EmailVerifiedAt 應仍為空

  Scenario: 重新註冊與作廢競爭：作廢提交後重新註冊不應對原 Email 寄出註冊驗證信
    Given 資料庫存在 Pending 未驗證一般帳號 "rereg.race@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    When 測試交易鎖定該佔用者資料列並送出重新註冊 "rereg.race@1111.com.tw" 請求等待鎖釋放
    And 測試交易將該佔用者作廢為 "<id>@void.invalid" 並標記權杖已使用後提交
    Then 等待中的請求應完成
    And 寄信佇列不應存在寄給 "rereg.race@1111.com.tw" 且主旨為 "請驗證您的會員信箱" 的信件

  Scenario: 忘記密碼與作廢競爭：作廢提交後忘記密碼不應對原 Email 寄出重設權杖
    Given 資料庫存在 Pending 未驗證一般帳號 "forgot.race@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    When 測試交易鎖定該佔用者資料列並送出忘記密碼 "forgot.race@1111.com.tw" 請求等待鎖釋放
    And 測試交易將該佔用者作廢為 "<id>@void.invalid" 並標記權杖已使用後提交
    Then 等待中的請求應完成
    And 寄信佇列不應存在寄給 "forgot.race@1111.com.tw" 且主旨為 "重設您的密碼" 的信件

  Scenario: EmailDispatchWorker 遇到收件者為 @void.invalid 時不實際寄信並標記完成
    Given 寄信佇列有一封寄給 "00000000-0000-0000-0000-000000000001@void.invalid" 的測試信件
    When EmailDispatchWorker 執行派發週期
    Then 該信件應標記為已處理且不應呼叫 SMTP 寄信器

  # ---- 雙邊寫入失敗不留半套（§5.1、§5.5） ----

  @isolated
  Scenario: OpenLDAP 無法使用時回傳 503，資料庫回滾（含作廢 Email）且不留半套
    Given 資料庫存在 Pending 未驗證一般帳號 "ldap.down@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 管理員已取得該佔用者的 memberId 準備作廢
    And 自建 OpenLDAP 服務已停止
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "ldap.down@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And 會員 "ldap.down@1111.com.tw" 的 Email 應仍為 "ldap.down@1111.com.tw" 且狀態為 "Pending"
    And 稽核紀錄不應有 "member.email_void"
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: 稽核資料表不存在時回傳 503，不寫入 OpenLDAP 且不留半套
    Given 資料庫的 audit_logs 資料表已被移除
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "audit.down@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 資料庫不應存在 Email 為 "audit.down@1111.com.tw" 的會員
    And OpenLDAP 不應存在 mail 為 "audit.down@1111.com.tw" 的條目

  # #173：稽核資料表正常、作廢 Email 途中的其他資料庫錯誤，不得回報「稽核未就緒」。
  Scenario: 作廢佔用者途中發生與稽核無關的資料庫錯誤時照實回 500，不得回報稽核未就緒
    Given 資料庫存在 Pending 未驗證一般帳號 "void.fault@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 資料庫設定在刪除信任裝置時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "void.fault@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 500
    And 該佔用者的 Email 應仍為 "void.fault@1111.com.tw" 且 SecurityStamp 未變
    And OpenLDAP 不應存在 mail 為 "void.fault@1111.com.tw" 的條目
    And 稽核紀錄不應有 "member.email_void"

  Scenario: 寫入 member.email_void 稽核失敗時仍回稽核未就緒
    Given 資料庫存在 Pending 未驗證一般帳號 "void.audit@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 資料庫設定在寫入 "member.email_void" 稽核時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "void.audit@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And 該佔用者的 Email 應仍為 "void.audit@1111.com.tw" 且 SecurityStamp 未變

  Scenario: LDAP 新增成功但寫入 member.ldap_create 稽核失敗時補償刪除 LDAP 條目並回滾作廢
    Given 資料庫存在 Pending 未驗證一般帳號 "comp.audit@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 資料庫設定在寫入 "member.ldap_create" 稽核時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "comp.audit@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And OpenLDAP 不應存在 mail 為 "comp.audit@1111.com.tw" 的條目
    And 資料庫不應存在 role 為 "employee" 且 Email 為 "comp.audit@1111.com.tw" 的會員
    And 該佔用者的 Email 應仍為 "comp.audit@1111.com.tw" 且 SecurityStamp 未變
    And 稽核紀錄不應有 "member.email_void"
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: LDAP 新增成功但資料庫提交失敗時補償刪除 LDAP 條目，且錯誤回應不含臨時密碼
    Given 資料庫存在 Pending 未驗證一般帳號 "comp.commit@1111.com.tw"，密碼為 "P@ssw0rd2026!" 並持有驗證權杖
    And 資料庫設定在提交新增 LDAP 員工時失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "comp.commit@1111.com.tw"，顯示名稱 "新員工" 並指定作廢該佔用者
    Then 回應狀態碼應為 5xx 且內容不含臨時密碼
    And OpenLDAP 不應存在 mail 為 "comp.commit@1111.com.tw" 的條目
    And 資料庫不應存在 role 為 "employee" 且 Email 為 "comp.commit@1111.com.tw" 的會員
    And 該佔用者的 Email 應仍為 "comp.commit@1111.com.tw" 且 SecurityStamp 未變
    And 稽核紀錄不應有 "member.email_void"
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: LDAP 新增成功但讀回或逾時失敗時補償刪除 LDAP 條目，且回傳 503
    Given 目錄服務設定在新增條目後讀回失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "comp.timeout@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/directory-unavailable"
    And OpenLDAP 不應存在 mail 為 "comp.timeout@1111.com.tw" 的條目
    And 資料庫不應存在 Email 為 "comp.timeout@1111.com.tw" 的會員

  Scenario: LDAP 新增成功但資料庫發生唯一索引衝突時補償刪除 LDAP 條目並回傳 409
    Given 資料庫設定在寫入 LDAP 會員時觸發唯一索引衝突
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "comp.unique@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-in-use"
    And OpenLDAP 不應存在 mail 為 "comp.unique@1111.com.tw" 的條目
    And 資料庫不應存在 role 為 "employee" 且 Email 為 "comp.unique@1111.com.tw" 的會員

  # ---- #216：收斂角色鎖與稽核表檢查前的保護 ----

  Scenario: 取不到角色鎖時建立員工回 500 且不留半套
    Given 目前資料庫取得角色鎖會失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "lock.new@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 500
    And 資料庫不應存在 Email 為 "lock.new@1111.com.tw" 的會員
    And OpenLDAP 不應存在 mail 為 "lock.new@1111.com.tw" 的條目
    And 稽核紀錄不應有 "member.ldap_create"

  Scenario: 取得角色鎖的當下操作者失去超級管理員身分，建立員工不生效
    Given 取得角色鎖的當下把 "root@1111.com.tw" 改為 "admin"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "demote.new@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 403
    And 資料庫不應存在 Email 為 "demote.new@1111.com.tw" 的會員
    And OpenLDAP 不應存在 mail 為 "demote.new@1111.com.tw" 的條目

  Scenario: 稽核資料表不存在時建立員工在任何寫入之前就回 503
    Given 資料庫的 audit_logs 資料表已被移除
    And 寫入資料表 "members" 會被拒絕
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "early.new@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"

  # 建立員工的稽核表檢查指定 public.，與其他呼叫端不同：表只在其他 schema 時視為未就緒。
  Scenario: 稽核資料表不在 public 時建立員工回 503
    Given 稽核資料表只存在於搜尋路徑上的其他 schema
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 建立員工 "schema.new@1111.com.tw"，顯示名稱 "新員工"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"
    And OpenLDAP 不應存在 mail 為 "schema.new@1111.com.tw" 的條目
