Feature: 依信件類別決定重試時間
  身為平台會員
  我希望郵件服務中斷幾小時後，通知信仍然會寄到
  以免漏掉停權、安全異動等重要通知

  # #172。通知類：拉長重試（至少撐過 8 小時中斷，但最終仍會放棄）。
  # 時效類（驗證碼、一次性連結）：維持最多 5 次，是防退化情境，實作前就應為綠燈。
  # 每個寫入 outbox 的地方各一個情境；審核結果通知信在 AdminApi.Tests 的 FailedEmails.feature。
  # 信件由真正的 API 流程產生，再搬到獨立資料庫交給 EmailDispatchWorker 以假時間派送。

  Scenario: 登出所有裝置通知
    Given 初始化測試伺服器
    And 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    And 主旨 "您已登出所有其他裝置"、收件者為該會員的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 通知信長時間寄不出去時最終會放棄
    Given 初始化測試伺服器
    And 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以密碼 "P@ssw0rd2026!" 呼叫登出所有裝置 API
    And 主旨 "您已登出所有其他裝置"、收件者為該會員的信件在郵件服務中斷 72 小時期間派送
    Then 該信件應放棄寄送，總嘗試次數超過 5 次

  Scenario: 手機號碼變更通知
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "phone-user@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "phone-user@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 已為手機 "0912000001" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000001" 的驗證碼變更手機為 "0912000001"
    And 主旨 "您的手機號碼已變更"、收件者 "phone-user@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 密碼登入停用通知
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "backoff@example.com"，密碼為 "P@ssw0rd2026!"
    And "backoff@example.com" 帳號累計已連續失敗 99 次
    When 從 IP "203.0.113.118" 以密碼 "Wrong-P@ssw0rd!" 登入 "backoff@example.com"
    And 主旨 "密碼登入已停用通知"、收件者 "backoff@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 新位置登入通知
    Given 初始化測試伺服器
    And 地理位置資料庫對 IP "198.51.100.102" 的查詢結果為國家 "JP"、城市 "Tokyo"
    And 已存在一名狀態為 "Active" 的會員，Email 為 "r172-loc@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "r172-loc@example.com" 在 10 天前曾從國家 "TW" 以 "desktop"、"Windows" 裝置成功登入
    When 會員 "r172-loc@example.com" 以密碼 "P@ssw0rd2026!" 從 IP "198.51.100.102" 使用 "Windows Chrome" 登入
    And 主旨 "新位置登入通知"、收件者 "r172-loc@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 二階段驗證異動通知
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "tfa-user@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 主旨 "已啟用二階段驗證"、收件者 "tfa-user@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 復原碼登入通知
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "login-tfa@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "login-tfa@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "login-tfa@example.com" 已啟用 Authenticator
    And 會員 "login-tfa@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "login-tfa@example.com" 以票證與第 1 組復原碼完成登入
    And 主旨 "已使用復原碼登入"、收件者 "login-tfa@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 登入 Email 已變更通知（舊信箱）
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "old-mail@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "old-mail@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "notify-new@example.com"
    When 使用者以寄到 "notify-new@example.com" 的確認信中的權杖確認 Email 變更
    And 主旨 "您的登入 Email 已變更"、收件者 "old-mail@example.com" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  @member-suspension
  Scenario: 停權通知
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有管理員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "bob@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 管理員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "調查中"
    When 主旨 "您的帳號已被停權"、收件者 "bob@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  @member-suspension
  Scenario: 復權通知
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有管理員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "bob@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 管理員 "amy@1111.com.tw" 已以密碼 "P@ssw0rd2026!" 停權 "bob@1111.com.tw"，原因 "調查中"
    When 管理員 "amy@1111.com.tw" 經由反向代理以密碼 "P@ssw0rd2026!" 復權 "bob@1111.com.tw"，原因 "調查完成"，客戶端 IP 為 "198.51.100.8"
    And 主旨 "您的帳號已恢復使用"、收件者 "bob@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  @administrator-management
  Scenario: 管理員角色異動通知
    Given 全新資料庫上啟動的測試伺服器
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    And 主旨 "您已被指派為平台管理員"、收件者 "amy@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  Scenario: 已有帳號通知
    Given 初始化測試伺服器
    And 系統已存在一筆狀態為 Active 的會員，Email 為 "r172-exists@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者僅以 Email "r172-exists@1111.com.tw" 呼叫申請註冊 API
    And 主旨 "您已有帳號"、收件者 "r172-exists@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  # 主旨與重設密碼連結信相同，但內容只是請員工洽管理員，屬通知類。
  Scenario: 員工不開放自助重設密碼的通知
    Given 初始化測試伺服器
    And 系統已存在一筆 LDAP 員工會員，Email 為 "r172-staff@1111.com.tw"
    When 使用者以 Email "r172-staff@1111.com.tw" 呼叫忘記密碼 API
    And 主旨 "重設您的密碼"、收件者 "r172-staff@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  @ldap @ldap-employee-mgmt
  Scenario: 管理員重設員工密碼通知
    Given 全新隔離環境啟動的測試伺服器與 OpenLDAP
    And 隔離環境已建立超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active LDAP 員工 "reset.ok@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 重設員工 "reset.ok@1111.com.tw" 的密碼
    And 主旨 "管理員已重設您的員工密碼"、收件者 "reset.ok@1111.com.tw" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

  @ldap @ldap-employee-mgmt
  Scenario Outline: 管理員修改員工 Email 的新舊信箱通知
    Given 全新隔離環境啟動的測試伺服器與 OpenLDAP
    And 隔離環境已建立超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 隔離環境已存在 Active 且已驗證的 LDAP 員工 "old.mail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 將員工 "old.mail@1111.com.tw" 的 Email 改為 "new.mail@1111.com.tw"
    And 主旨 "<主旨>"、收件者 "<收件者>" 的信件在郵件服務中斷 8 小時期間派送
    Then 該信件應在服務恢復後寄出

    Examples:
      | 主旨                              | 收件者               |
      | 您的員工帳號 Email 已被管理員變更 | old.mail@1111.com.tw |
      | 您的員工帳號已變更為此 Email      | new.mail@1111.com.tw |

  # ---- 時效類：維持現行 ----

  Scenario: 註冊驗證連結信維持最多 5 次
    Given 初始化測試伺服器
    When 使用者僅以 Email "r172-new@1111.com.tw" 呼叫申請註冊 API
    And 主旨 "請驗證您的會員信箱"、收件者 "r172-new@1111.com.tw" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  Scenario: 重設密碼連結信維持最多 5 次
    Given 初始化測試伺服器
    And 系統已存在一筆狀態為 Active 的會員，Email 為 "r172-forgot@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    When 使用者以 Email "r172-forgot@1111.com.tw" 呼叫忘記密碼 API
    And 主旨 "重設您的密碼"、收件者 "r172-forgot@1111.com.tw" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  Scenario: Email 變更確認連結信維持最多 5 次
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "old-mail@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "old-mail@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    When 會員 "old-mail@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "new-mail@example.com"
    And 主旨 "請確認您的新 Email"、收件者 "new-mail@example.com" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  @ldap
  Scenario: 員工信箱驗證連結信維持最多 5 次
    Given 初始化整合測試伺服器與自建 OpenLDAP
    And 已存在一名 Active 且 Email 未驗證的 LDAP 員工 "r172-emp-verify@1111.com.tw"
    And 該員工已登入並持有 Session Cookie
    When 該員工呼叫 POST /api/v1/member/email/verification
    And 主旨 "請驗證您的員工信箱"、收件者 "r172-emp-verify@1111.com.tw" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  Scenario: 二階段驗證碼信維持最多 5 次
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "eotp@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "eotp@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    When 會員 "eotp@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 主旨 "二階段驗證碼"、收件者 "eotp@example.com" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  Scenario: 設定密碼驗證碼信維持最多 5 次
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "microsoft"
    And 假提供者的使用者為 sub "g-1720"、email "r172-setpw@example.com"、email 已驗證、name "設密碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 寄送設定密碼驗證碼
    And 主旨 "設定密碼驗證碼"、收件者 "r172-setpw@example.com" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄

  Scenario: 社群登入 Email 驗證碼信維持最多 5 次
    Given 初始化測試伺服器，並啟用社群登入提供者 "google"
    And 假提供者的使用者為 sub "g-1721"，沒有 email，name "補填會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以補填票證送出 Email "r172-filled@example.com"
    And 主旨 "社群登入 Email 驗證碼"、收件者 "r172-filled@example.com" 的信件在郵件服務中斷 1 小時期間派送
    Then 該信件應只嘗試 5 次即放棄
