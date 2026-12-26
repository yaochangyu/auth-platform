Feature: 二階段驗證：Authenticator（TOTP）與復原碼
  身為重視帳號安全的會員
  我希望能綁定 Authenticator、取得復原碼，並能在需要時關閉
  以便密碼外洩時帳號仍有第二道防線

  # 流程：setup（密碼）→ 取得密鑰 → enable（輸入 Authenticator 目前的 6 碼）→ 一次性取得 10 組復原碼。
  # TOTP：RFC 6238（HMAC-SHA1、30 秒、6 位數），容許前後各 1 個區間的誤差；同一個區間（含更早）的碼不可重複使用。
  # 關閉：密碼＋第二因子（TOTP 碼或復原碼擇一）；第二因子錯誤與密碼登入失敗共用同一組退避與帳號累計（login-backoff.md）。
  # 所有端點限第一方 Cookie；啟用、關閉、重新產生復原碼都寄 Email 通知，不撤銷任何 Session。
  # 「復原碼用過即作廢」於 #74（登入時使用復原碼）驗證；這裡驗證關閉時刪除全部復原碼。
  # 「介面揭露只綁 Email OTP 的風險」在前端二階段驗證頁（TwoFactorView.vue）呈現。
  # 待啟用的密鑰：10 分鐘內有效、最多容許 5 次錯誤驗證碼，超過即作廢（不計入退避，避免有 Session 的人故意讓會員等待）。
  # 判斷順序（disable、重新產生復原碼）：停用 403 → 等待中 429 → 密碼 401 → 未啟用 409 → 第二因子 400（計入失敗次數）。
  # 復原碼：10 碼 Crockford Base32（無 I、L、O、U）分成 5-5，輸入時不分大小寫、可省略連字號、容許前後空白。
  # 2FA 完全關閉時一併清除信任裝置（規格 Story 17），情境見 TrustedDevice.feature。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "tfa-user@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 預設未啟用
    Then 會員 "tfa-user@example.com" 的二階段驗證狀態應為未啟用

  Scenario: 設定時回傳密鑰與 otpauth 網址，但尚未啟用
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    Then 回應狀態碼應為 200
    And 回應應包含 Base32 密鑰與以 "otpauth://totp/" 開頭的網址
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為未啟用

  Scenario: 設定時密碼錯誤，不影響先前已成功設定的待啟用密鑰
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "Wrong-P@ssw0rd!" 開始綁定 Authenticator
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200

  Scenario: 停權會員不能設定
    Given 會員 "tfa-user@example.com" 已被停權
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And 資料庫中不應有該會員的二階段驗證資料

  Scenario: 輸入正確驗證碼才啟用，並一次性取得 10 組不重複的復原碼
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200
    And 回應應包含 10 組格式正確且不重複的復原碼
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼
    And "tfa-user@example.com" 應收到 1 封主旨為 "已啟用二階段驗證" 的信
    And 該信內容不應包含任何復原碼
    And 該信內容不應包含密鑰
    And 查詢二階段驗證狀態的回應不應包含密鑰

  Scenario: 啟用不撤銷其他裝置的 Session
    Given 會員 "tfa-user@example.com" 在另一台裝置也登入並持有 Session Cookie
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200
    And 另一台裝置的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 啟用時驗證碼錯誤，仍未啟用，之後正確的碼可以啟用
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入驗證碼 "000000" 啟用
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為未啟用
    And "tfa-user@example.com" 應收到 0 封主旨為 "已啟用二階段驗證" 的信
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200

  Scenario Outline: 容許前後各一個 30 秒區間的時間誤差，再遠就不行
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入與現在相差 <偏移> 秒的驗證碼啟用
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 偏移 | 狀態 |
      | -60  | 400  |
      | -30  | 200  |
      | 0    | 200  |
      | 30   | 200  |
      | 60   | 400  |

  Scenario: 啟用的驗證碼格式不合法
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入驗證碼 "12345" 啟用
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

  Scenario: 待啟用的密鑰超過 10 分鐘就作廢
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    And 時間經過 11 分鐘
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-setup-not-started"

  Scenario: 待啟用的密鑰 9 分鐘內仍可啟用
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    And 時間經過 9 分鐘
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200

  Scenario: 啟用時連續輸錯 5 次，待啟用的密鑰作廢，但不觸發退避
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    And 會員 "tfa-user@example.com" 連續 5 次輸入驗證碼 "000000" 啟用
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-setup-not-started"
    And 會員 "tfa-user@example.com" 的失敗次數應為 0
    And 以 Email "tfa-user@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 200

  Scenario: 還沒設定就啟用
    When 會員 "tfa-user@example.com" 輸入驗證碼 "123456" 啟用
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-setup-not-started"

  Scenario: 重新設定會取代尚未啟用的舊密鑰
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    And 會員 "tfa-user@example.com" 記下目前的密鑰為舊密鑰
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 以舊密鑰輸入目前的驗證碼啟用
    Then 回應狀態碼應為 400
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 200

  Scenario: 已啟用時不能再設定
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-already-enabled"

  Scenario: 已啟用時不能再啟用一次
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 輸入 Authenticator 目前的驗證碼啟用
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-already-enabled"

  Scenario: 密鑰以 Data Protection 加密儲存、復原碼只存雜湊
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    Then 資料庫中的 TOTP 密鑰應是以 Data Protection 加密過的，解密後等於設定時的密鑰
    And 資料庫中應有該會員 10 筆只存雜湊的復原碼

  Scenario: 啟用時使用相差 30 秒的驗證碼，記下的是比對到的區間
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入與現在相差 30 秒的驗證碼啟用
    Then 回應狀態碼應為 200
    When 時間經過 30 秒
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 400
    When 時間經過 30 秒
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 啟用時使用前一個區間的驗證碼，目前區間的碼仍可使用
    Given 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "tfa-user@example.com" 輸入與現在相差 -30 秒的驗證碼啟用
    Then 回應狀態碼應為 200
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 同一個時間區間的驗證碼不可重複使用
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator 並維持在啟用當下的時間區間
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼
    When 時間經過 30 秒
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 用過的區間之前的驗證碼也不能再用，之後的區間才可以
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator 並維持在啟用當下的時間區間
    When 時間經過 30 秒
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與相差 -30 秒的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 400
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 用 Authenticator 驗證碼關閉，刪除密鑰與全部復原碼並通知
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為未啟用
    And 資料庫中不應有該會員的二階段驗證資料
    And "tfa-user@example.com" 應收到 1 封主旨為 "已關閉二階段驗證" 的信

  Scenario: 用復原碼關閉
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與第 3 組復原碼關閉二階段驗證
    Then 回應狀態碼應為 204
    And 資料庫中不應有該會員的二階段驗證資料

  Scenario Outline: 復原碼不分大小寫、可省略連字號、容許前後空白
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與<變形>的第 2 組復原碼關閉二階段驗證
    Then 回應狀態碼應為 204

    Examples:
      | 變形       |
      | 小寫       |
      | 去掉連字號 |
      | 前後有空白 |

  Scenario: 關閉時密碼錯誤，與登入共用失敗計數，仍維持啟用
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "Wrong-P@ssw0rd!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 401
    And 會員 "tfa-user@example.com" 的失敗次數應為 1
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 關閉時第二因子錯誤，計入失敗次數，成功後歸零
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 關閉二階段驗證
    Then 回應狀態碼應為 400
    And 會員 "tfa-user@example.com" 的失敗次數應為 1
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與復原碼 "AAAAA-BBBBB" 關閉二階段驗證
    Then 回應狀態碼應為 400
    And 會員 "tfa-user@example.com" 的失敗次數應為 2
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204
    And 會員 "tfa-user@example.com" 的失敗次數應為 0

  Scenario: 第二因子連續錯誤要求等待，等待中連正確的碼也被擋
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 連續 4 次關閉二階段驗證
    Then 回應狀態碼應為 400
    And 回應應要求等待 5 秒
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼
    And 以 Email "tfa-user@example.com" 與密碼 "P@ssw0rd2026!" 登入應回應 429
    When 時間經過 5 秒
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 204
    And 會員 "tfa-user@example.com" 的失敗次數應為 0

  Scenario: 等待中即使密碼錯誤也回 429，不洩漏密碼是否正確
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 連續 4 次關閉二階段驗證
    When 會員 "tfa-user@example.com" 以密碼 "Wrong-P@ssw0rd!" 與目前的驗證碼關閉二階段驗證
    Then 回應狀態碼應為 429

  Scenario Outline: 關閉時第二因子欄位不合法
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 關閉二階段驗證，驗證碼為 "<碼>"，復原碼為 "<復原碼>"
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤
    And 會員 "tfa-user@example.com" 的失敗次數應為 0

    Examples:
      | 碼     | 復原碼      |
      |        |             |
      | 123456 | AAAAA-BBBBB |
      | 12345  |             |

  Scenario: 重新產生復原碼：舊的全部作廢，只回應一次，並通知
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼重新產生復原碼
    Then 回應狀態碼應為 200
    And 回應應包含 10 組格式正確且不重複的復原碼
    And 新的復原碼與啟用時取得的復原碼沒有任何重複
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼
    And "tfa-user@example.com" 應收到 1 封主旨為 "已重新產生復原碼" 的信
    And 該信內容不應包含任何復原碼
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組舊復原碼關閉二階段驗證
    Then 回應狀態碼應為 400
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組新復原碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 重新產生復原碼可以用復原碼當第二因子，該復原碼隨之作廢
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼重新產生復原碼
    Then 回應狀態碼應為 200
    And 會員 "tfa-user@example.com" 的二階段驗證狀態應為已啟用且剩餘 10 組復原碼

  Scenario: 重新產生復原碼需要正確密碼
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "Wrong-P@ssw0rd!" 與目前的驗證碼重新產生復原碼
    Then 回應狀態碼應為 401
    And 會員 "tfa-user@example.com" 的失敗次數應為 1
    And "tfa-user@example.com" 應收到 0 封主旨為 "已重新產生復原碼" 的信

  Scenario: 重新產生復原碼需要第二因子，錯誤會計入失敗次數，舊復原碼不變
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 重新產生復原碼
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-two-factor-code"
    And 會員 "tfa-user@example.com" 的失敗次數應為 1
    And "tfa-user@example.com" 應收到 0 封主旨為 "已重新產生復原碼" 的信
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼關閉二階段驗證
    Then 回應狀態碼應為 204

  Scenario: 重新產生復原碼時退避等待中回 429
    Given 會員 "tfa-user@example.com" 已啟用 Authenticator
    And 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 連續 4 次關閉二階段驗證
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼重新產生復原碼
    Then 回應狀態碼應為 429

  Scenario Outline: 尚未啟用時，需要已啟用才有意義的操作回 409
    When 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 呼叫 "<端點>"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-not-enabled"

    Examples:
      | 端點                                       |
      | POST /api/v1/member/two-factor/recovery-codes |
      | POST /api/v1/member/two-factor/disable        |

  Scenario Outline: 未登入回 401、第三方 Bearer 回 403
    When 匿名使用者呼叫 "<端點>"
    Then 回應狀態碼應為 401
    When 會員 "tfa-user@example.com" 改以含 "<範疇>" 範疇的 Bearer Token 呼叫 "<端點>"
    Then 回應狀態碼應為 403

    Examples:
      | 端點                                          | 範疇    |
      | GET /api/v1/member/two-factor                  | profile |
      | POST /api/v1/member/two-factor/totp/setup      | openid  |
      | POST /api/v1/member/two-factor/totp/enable     | profile |
      | POST /api/v1/member/two-factor/recovery-codes  | profile |
      | POST /api/v1/member/two-factor/disable         | openid  |

  # #176：確認請求在啟用提交前已讀到有效權杖，仍不得在啟用作廢權杖後把 Email 改掉。
  Scenario: 啟用 Authenticator 與確認 Email 變更並行時，已作廢的變更權杖不得生效
    Given 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "tfa-new@example.com"
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 鎖住會員 "tfa-user@example.com" 的變更權杖列後依序送出"啟用 Authenticator"與確認 Email 變更並放鎖
    Then 並行的"啟用 Authenticator"應回應 200，確認 Email 變更應回應 410
    And 會員 "tfa-user@example.com" 目前的登入 Email 仍為 "tfa-user@example.com"
    And "tfa-user@example.com" 應收到 0 封主旨為 "您的登入 Email 已變更" 的信

  # #176：確認 Email 變更先完成時，並行啟用 Authenticator 的通知應寄到新 Email。
  Scenario: 確認 Email 變更先完成時，並行啟用 Authenticator 的通知應寄到新 Email
    Given 會員 "tfa-user@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "tfa-new@example.com"
    And 會員 "tfa-user@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 鎖住會員 "tfa-user@example.com" 的會員列後依序送出確認 Email 變更與"啟用 Authenticator"並放鎖
    Then 並行的"啟用 Authenticator"應回應 200，確認 Email 變更應回應 200
    And 會員 "tfa-user@example.com" 目前的登入 Email 應為 "tfa-new@example.com"
    And "tfa-new@example.com" 應收到 1 封主旨為 "已啟用二階段驗證" 的信
    And "tfa-user@example.com" 應收到 0 封主旨為 "已啟用二階段驗證" 的信
