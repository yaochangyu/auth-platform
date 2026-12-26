Feature: 並行申請 Email 變更
  身為會員
  我希望同時送出的兩次變更申請只有一次生效
  以便任何時候都只有一個有效的變更權杖

  # 工單 #174。延後變更權杖的寫入，讓兩個請求穩定重疊。
  # 後到者視同 60 秒冷卻中（429），見 EmailChange.feature。

  Background:
    Given 放慢變更權杖寫入的測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "twice@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "twice@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 首次申請就並行送出兩次
    When 會員 "twice@example.com" 同時申請將 Email 變更為 "first-a@example.com" 與 "first-b@example.com"
    Then 會員 "twice@example.com" 應只有 1 個有效的 Email 變更權杖
    And 兩次申請的回應狀態碼應為 202 與 429

  Scenario: 冷卻結束後並行送出兩次
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "earlier@example.com"
    And 時間經過 60 秒
    When 會員 "twice@example.com" 同時申請將 Email 變更為 "later-a@example.com" 與 "later-b@example.com"
    Then 會員 "twice@example.com" 應只有 1 個有效的 Email 變更權杖
    And 兩次申請的回應狀態碼應為 202 與 429

  Scenario: 冷卻結束後重新申請與確認舊權杖並行
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 申請將 Email 變更為 "earlier@example.com"
    And 時間經過 60 秒
    When 會員 "twice@example.com" 申請變更為 "newer@example.com" 並同時確認寄到 "earlier@example.com" 的舊權杖
    Then 重新申請應回應 202 且確認舊權杖應回應 410
    And 會員 "twice@example.com" 目前的登入 Email 仍為 "twice@example.com"

  # #182 (1)：申請通過舊密碼驗證後、取得會員鎖前，改密碼先提交時，申請不得寫入有效權杖。
  Scenario: 申請通過舊密碼驗證後改密碼先提交時，申請不得寫入有效權杖
    When 會員 "twice@example.com" 申請將 Email 變更為 "after-pw@example.com" 並於取得會員鎖前由"改密碼"先提交
    Then 延後提交的 Email 變更申請應回應 401
    And 延後申請的錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖
    And "after-pw@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "twice@example.com" 的失敗次數應為 0

  # #182 (1)：申請通過舊密碼驗證後、取得會員鎖前，忘記密碼重設先提交時，申請不得寫入有效權杖。
  Scenario: 申請通過舊密碼驗證後重設密碼先提交時，申請不得寫入有效權杖
    Given 會員 "twice@example.com" 已申請忘記密碼並取得重設權杖
    When 會員 "twice@example.com" 申請將 Email 變更為 "after-reset@example.com" 並於取得會員鎖前由"重設密碼"先提交
    Then 延後提交的 Email 變更申請應回應 401
    And 延後申請的錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖
    And "after-reset@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "twice@example.com" 的失敗次數應為 0

  # #182 (1)：申請先寫入權杖並提交時，並行的改密碼應作廢剛寫入的權杖（PasswordChanger 鎖內保護）。
  Scenario: 申請 Email 變更與改密碼並行且申請先提交時，權杖應被作廢
    When 會員 "twice@example.com" 申請將 Email 變更為 "pw-after-req@example.com" 並於寫入權杖前同時"改密碼"
    Then 申請與並行操作應分別回應 202 與 200
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖

  # #182 (2)：申請通過無 2FA 檢查後、取得會員鎖前，啟用 Authenticator 先提交時，申請應要求第二因子（#174 保護）。
  Scenario: 申請通過無 2FA 檢查後啟用 Authenticator 先提交時，申請應要求第二因子
    Given 會員 "twice@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "twice@example.com" 申請將 Email 變更為 "bypass-2fa@example.com" 並於取得會員鎖前由"啟用 Authenticator"先提交
    Then 延後提交的 Email 變更申請應回應 400
    And 延後申請的錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-required"
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖
    And "bypass-2fa@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  # #182 (2)：申請先寫入權杖並提交時，並行的啟用 Authenticator 應作廢剛寫入的權杖（#176 保護）。
  Scenario: 申請 Email 變更與啟用 Authenticator 並行且申請先提交時，權杖應被作廢
    Given 會員 "twice@example.com" 已以密碼 "P@ssw0rd2026!" 開始綁定 Authenticator
    When 會員 "twice@example.com" 申請將 Email 變更為 "totp-after-req@example.com" 並於寫入權杖前同時"啟用 Authenticator"
    Then 申請與並行操作應分別回應 202 與 200
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖

  # #182 (2)：申請通過無 2FA 檢查後、取得會員鎖前，綁定 Email 驗證碼先提交時，申請應要求第二因子（#174 保護）。
  Scenario: 申請通過無 2FA 檢查後綁定 Email 驗證碼先提交時，申請應要求第二因子
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "twice@example.com" 申請將 Email 變更為 "bypass-eotp@example.com" 並於取得會員鎖前由"綁定 Email 驗證碼"先提交
    Then 延後提交的 Email 變更申請應回應 400
    And 延後申請的錯誤類型應為 "https://auth.1111.com.tw/errors/two-factor-required"
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖
    And "bypass-eotp@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信

  # #182 (2)：申請先寫入權杖並提交時，並行的綁定 Email 驗證碼應作廢剛寫入的權杖（#176 保護）。
  Scenario: 申請 Email 變更與綁定 Email 驗證碼並行且申請先提交時，權杖應被作廢
    Given 會員 "twice@example.com" 以密碼 "P@ssw0rd2026!" 寄出 "啟用" 用的 Email 驗證碼
    When 會員 "twice@example.com" 申請將 Email 變更為 "eotp-after-req@example.com" 並於寫入權杖前同時"綁定 Email 驗證碼"
    Then 申請與並行操作應分別回應 202 與 200
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖

  # #182 (3)：申請先寫入權杖並提交時，並行的登出所有裝置應作廢剛寫入的權杖（#176 保護）。
  Scenario: 申請 Email 變更與登出所有裝置並行且申請先提交時，權杖應被作廢
    When 會員 "twice@example.com" 申請將 Email 變更為 "logout-after-req@example.com" 並於寫入權杖前同時"登出所有裝置"
    Then 申請與並行操作應分別回應 202 與 200
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖

  # #182 (3)：跨裝置登出所有裝置先提交時，被撤銷裝置的申請入鎖後不得寫入有效權杖。
  Scenario: 跨裝置登出所有裝置先提交時，被撤銷裝置的 Email 變更申請不得寫入有效權杖
    Given 會員 "twice@example.com" 在另一台裝置也登入並持有 Session Cookie
    When 會員 "twice@example.com" 於另一台裝置申請將 Email 變更為 "revoked-session@example.com" 並於取得會員鎖前由原裝置"登出所有裝置"先提交
    Then 延後提交的 Email 變更申請應回應 401
    And 延後申請的錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 會員 "twice@example.com" 應只有 0 個有效的 Email 變更權杖
    And "revoked-session@example.com" 應收到 0 封主旨為 "請確認您的新 Email" 的信
    And 會員 "twice@example.com" 的失敗次數應為 0
