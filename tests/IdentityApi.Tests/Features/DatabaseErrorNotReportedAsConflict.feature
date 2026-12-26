Feature: 資料庫錯誤不得誤報為衝突（#170）
  身為會員
  我希望資料庫發生與重複資料無關的錯誤時，系統照實回報失敗
  以便不會被「已被使用」「已啟用」「請稍後再試」之類的訊息誤導

  # 以 EF Core 攔截器讓指定資料表的寫入丟出非唯一索引衝突的 SQLSTATE（42501 權限不足、23503 外鍵）。
  # 不可用暫時性錯誤碼（53xxx、40001 等）：EF 會包成 InvalidOperationException，不會進到 catch (DbUpdateException)。

  Scenario Outline: 寄 Email 驗證碼時寫入失敗，不得回報寄送太頻繁
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dberr-send-<錯誤碼>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dberr-send-<錯誤碼>@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 之後執行 "INSERT INTO email_otps" 時資料庫回報錯誤碼 "<錯誤碼>"
    When 會員 "dberr-send-<錯誤碼>@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And "dberr-send-<錯誤碼>@example.com" 應收到 0 封主旨為 "二階段驗證碼" 的信

    Examples:
      | 錯誤碼 |
      | 42501  |
      | 23503  |

  Scenario Outline: 啟用 Email 驗證碼時寫入失敗，不得回報已啟用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dberr-enable-<錯誤碼>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dberr-enable-<錯誤碼>@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "dberr-enable-<錯誤碼>@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 之後執行 "INSERT INTO email_otp_factors" 時資料庫回報錯誤碼 "<錯誤碼>"
    When 會員 "dberr-enable-<錯誤碼>@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 會員 "dberr-enable-<錯誤碼>@example.com" 的二階段驗證狀態應為 Authenticator "未綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 0 組復原碼
    When 解除模擬的資料庫錯誤
    And 會員 "dberr-enable-<錯誤碼>@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 回應狀態碼應為 200

    Examples:
      | 錯誤碼 |
      | 42501  |
      | 23503  |

  Scenario Outline: 確認 Email 變更時寫入失敗，不得回報 Email 已被使用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dberr-change-<錯誤碼>@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dberr-change-<錯誤碼>@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "dberr-change-<錯誤碼>@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "dberr-changed-<錯誤碼>@example.com"
    And 之後執行 "UPDATE members" 時資料庫回報錯誤碼 "<錯誤碼>"
    When 使用者以寄到 "dberr-changed-<錯誤碼>@example.com" 的確認信中的權杖確認 Email 變更
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 會員 "dberr-change-<錯誤碼>@example.com" 目前的登入 Email 仍為 "dberr-change-<錯誤碼>@example.com"

    Examples:
      | 錯誤碼 |
      | 42501  |
      | 23503  |

  Scenario Outline: 社群補填註冊時寫入失敗，不得回報 Email 已被使用
    Given 初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 "google"
    And 假提供者的使用者為 sub "g-1700-<錯誤碼>"，沒有 email，name "寫入失敗"
    And 瀏覽器已以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 使用者以補填票證送出 Email "dberr-signup-<錯誤碼>@example.com"
    Then 回應狀態碼應為 202
    Given 之後執行 "INSERT INTO members" 時資料庫回報錯誤碼 "<錯誤碼>"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "dberr-signup-<錯誤碼>@example.com"
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 資料庫不應有 Email 為 "dberr-signup-<錯誤碼>@example.com" 的會員
    When 解除模擬的資料庫錯誤
    And 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "dberr-signup-<錯誤碼>@example.com"
    Then 回應狀態碼應為 200

    Examples:
      | 錯誤碼 |
      | 42501  |
      | 23503  |

  Scenario Outline: 綁定社群帳號時寫入失敗，不得回報已被綁定
    Given 初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 "google"
    And 已存在一名 Email 已驗證 的 Active 會員，Email 為 "dberr-link-<錯誤碼>@example.com"，密碼為 "P@ssw0rd2026!"
    And 該會員以密碼 "P@ssw0rd2026!" 登入並記下 Session 為 "甲"
    And 假提供者的使用者為 sub "g-1701-<錯誤碼>"、email "dberr-link-g-<錯誤碼>@example.com"、email 已驗證、name "寫入失敗"
    And 之後執行 "INSERT INTO external_identities" 時資料庫回報錯誤碼 "<錯誤碼>"
    When 以 Session "甲" 發起綁定 "google"，returnUrl 為 "https://member.1111.com.tw/security"，並在提供者端同意
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 500
    And 提供者使用者代號為 "g-1701-<錯誤碼>" 的社群身分應有 0 筆

    Examples:
      | 錯誤碼 |
      | 42501  |
      | 23503  |

  # ---------- 唯一索引衝突維持原本的回應 ----------

  Scenario: 首次寄 Email 驗證碼撞到唯一索引，仍回寄送太頻繁
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dup-send@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dup-send@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 之後執行 "INSERT INTO email_otps" 時資料庫回報錯誤碼 "23505"
    When 會員 "dup-send@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-otp-rate-limited"

  Scenario: 啟用 Email 驗證碼撞到唯一索引，仍回已啟用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dup-enable@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dup-enable@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "dup-enable@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 之後執行 "INSERT INTO email_otp_factors" 時資料庫回報錯誤碼 "23505"
    When 會員 "dup-enable@example.com" 輸入最近寄到的 Email 驗證碼綁定
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-already-enabled"

  Scenario: 確認 Email 變更撞到唯一索引，仍回 Email 已被使用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "dup-change@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "dup-change@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "dup-change@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "dup-changed@example.com"
    And 之後執行 "UPDATE members" 時資料庫回報錯誤碼 "23505"
    When 使用者以寄到 "dup-changed@example.com" 的確認信中的權杖確認 Email 變更
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-already-in-use"

  Scenario: 社群補填註冊撞到唯一索引，仍回 Email 已被使用
    Given 初始化可模擬資料庫錯誤的測試伺服器，並啟用社群登入提供者 "google"
    And 假提供者的使用者為 sub "g-1702"，沒有 email，name "撞到重複"
    And 瀏覽器已以 "google" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"，並在提供者端同意
    When 使用者以補填票證送出 Email "dup-signup@example.com"
    Then 回應狀態碼應為 202
    Given 之後執行 "INSERT INTO members" 時資料庫回報錯誤碼 "23505"
    When 使用者以補填票證與最近寄到的驗證碼完成註冊，Email 為 "dup-signup@example.com"
    Then 模擬的資料庫錯誤應已發生
    And 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/email-taken"

  # ---------- 確認 Email 變更時，驗證碼列已被別人刪掉（DbUpdateConcurrencyException） ----------

  Scenario: 並行的另一個請求已用掉變更權杖，回權杖已使用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "race-used@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "race-used@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "race-used@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "race-used@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "race-used-new@example.com"
    And 清除 "race-used@example.com" 的 Email 驗證碼之前，另一個請求搶先用掉變更權杖並刪掉該驗證碼
    When 使用者以寄到 "race-used-new@example.com" 的確認信中的權杖確認 Email 變更
    Then 模擬的插隊應已改到 2 筆資料
    And 回應狀態碼應為 410
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/verification-token-expired"
    And 會員 "race-used@example.com" 目前的登入 Email 仍為 "race-used@example.com"

  Scenario: 清除 Worker 只刪掉驗證碼、權杖仍有效，不得回報衝突或已使用
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "race-purge@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "race-purge@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "race-purge@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    And 會員 "race-purge@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "race-purge-new@example.com"
    And 清除 "race-purge@example.com" 的 Email 驗證碼之前，清除 Worker 搶先刪掉該驗證碼
    When 使用者以寄到 "race-purge-new@example.com" 的確認信中的權杖確認 Email 變更
    Then 模擬的插隊應已改到 1 筆資料
    And 回應狀態碼應為 500
    And 會員 "race-purge@example.com" 目前的登入 Email 仍為 "race-purge@example.com"

  # ---------- 啟動時同步內建 Client ----------

  Scenario: 更新內建 Client 時寫入失敗，服務應啟動失敗
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 之後執行 "UPDATE openiddict_applications" 時資料庫回報錯誤碼 "42501"
    When 另一台伺服器啟動並同步內建 Client
    Then 模擬的資料庫錯誤應已發生
    And 該伺服器應啟動失敗

  Scenario: 同步內建 Client 撞到唯一索引，視為別的實例已寫入，照常啟動
    Given 初始化可模擬資料庫錯誤的測試伺服器
    And 之後執行 "UPDATE openiddict_applications" 時資料庫回報錯誤碼 "23505"
    When 另一台伺服器啟動並同步內建 Client
    Then 模擬的資料庫錯誤應已發生
    And 該伺服器應啟動成功
