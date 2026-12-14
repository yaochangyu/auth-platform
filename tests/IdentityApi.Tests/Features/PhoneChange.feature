Feature: 綁定與變更手機號碼
  身為會員
  我希望在輸入密碼並通過新手機的簡訊驗證後，綁定或更換我的手機
  以便手機號碼不會在沒有密碼的情況下被他人（或第三方應用程式）覆寫

  # 流程：先以 send-sms-otp（用途：手機驗證）把驗證碼寄到「新手機」→ PUT /api/v1/member/phone（密碼＋新手機＋驗證碼）。
  # 驗證順序：驗證 → 密碼（錯誤 401，驗證碼不消耗）→ 會員狀態 → 與目前手機相同 → 驗證碼 → 手機衝突。
  # 限第一方 Cookie；成功後寄 Email 通知會員（手機只顯示末三碼）；不撤銷 Session。
  # 既有 verify-phone 只校驗驗證碼，不再寫入會員（見 SmsOtpEndpoints.feature）。
  # 手機號碼與 Email 一樣，每個情境會加上獨有的後綴（9 開頭 10 碼會依情境雜湊成另一組號碼）。
  # 只接受 09 開頭 10 碼（不收國際格式，避免 0912… 與 +886912… 分別被兩個會員綁定）。
  # 目前手機若「尚未驗證」（註冊時填寫、從未驗證過），允許用 PUT 對同一支號碼補驗證；已驗證才回 phone-unchanged。
  # 通知只寄 Email（手機遮罩為前面全星號＋末三碼），不通知舊手機。
  # 手機只有「已驗證」才獨占（資料庫為過濾唯一索引）；註冊時填寫但未驗證的號碼不擋人，驗證綁定後其他會員的同號碼未驗證值失效（#86）。
  # 已知不處理（另開工單）：verify-phone 仍會消耗驗證碼。
  # 已知不處理（另開工單）：輸錯密碼不計入鎖定也不限流（與改密碼、登出所有裝置一致）。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "phone-user@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "phone-user@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie

  Scenario: 第一次綁定手機成功，並寄通知信到會員 Email
    Given 已為手機 "0912000001" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000001" 的驗證碼變更手機為 "0912000001"
    Then 回應狀態碼應為 200
    And 回應的手機應為 "0912000001"
    And 會員 "phone-user@example.com" 的手機應為 "0912000001"
    And 會員 "phone-user@example.com" 的手機驗證時間應為目前時間
    And "phone-user@example.com" 應收到 1 封主旨為 "您的手機號碼已變更" 的信
    And 該信內容應包含手機 "0912000001" 的遮罩
    And 該信內容不應包含完整手機 "0912000001"
    And 會員 "phone-user@example.com" 的 Session Cookie 呼叫取得個人檔案 API 應回應 200

  Scenario: 更換手機成功，新手機可以登入、舊手機不能
    Given 會員 "phone-user@example.com" 已綁定手機 "0912000002"
    And 已為手機 "0912000003" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000003" 的驗證碼變更手機為 "0912000003"
    Then 回應狀態碼應為 200
    And 會員 "phone-user@example.com" 的手機應為 "0912000003"
    And 以手機 "0912000003" 與密碼 "P@ssw0rd2026!" 登入應回應 200
    And 以手機 "0912000002" 與密碼 "P@ssw0rd2026!" 登入應回應 401

  Scenario: 密碼錯誤回 401，手機不變且不寄信，驗證碼也沒被消耗
    Given 已為手機 "0912000004" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "Wrong-P@ssw0rd!" 與手機 "0912000004" 的驗證碼變更手機為 "0912000004"
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-credentials"
    And 會員 "phone-user@example.com" 的手機應為空
    And "phone-user@example.com" 應收到 0 封主旨為 "您的手機號碼已變更" 的信
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000004" 的驗證碼變更手機為 "0912000004"
    Then 回應狀態碼應為 200

  Scenario: 驗證碼錯誤回 400，手機不變且不寄信
    Given 已為手機 "0912000005" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 變更手機為 "0912000005"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-sms-otp"
    And 會員 "phone-user@example.com" 的手機應為空
    And "phone-user@example.com" 應收到 0 封主旨為 "您的手機號碼已變更" 的信

  Scenario: 寄給另一支手機的驗證碼不能用在這支手機
    Given 已為手機 "0912000006" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000006" 的驗證碼變更手機為 "0912000007"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-sms-otp"
    And 會員 "phone-user@example.com" 的手機應為空

  Scenario: 驗證碼過期回 400
    Given 已為手機 "0912000008" 發送驗證碼
    And 手機 "0912000008" 的驗證碼已過期
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000008" 的驗證碼變更手機為 "0912000008"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/sms-otp-expired"
    And 會員 "phone-user@example.com" 的手機應為空

  Scenario: 連續輸錯 5 次驗證碼後，正確的驗證碼也不能用
    Given 已為手機 "0912000009" 發送驗證碼
    And 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "000000" 連續 5 次變更手機為 "0912000009"
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000009" 的驗證碼變更手機為 "0912000009"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/sms-otp-max-attempts"
    And 會員 "phone-user@example.com" 的手機應為空

  Scenario: 驗證碼只能用一次
    Given 已為手機 "0912000010" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000010" 的驗證碼變更手機為 "0912000010"
    Then 回應狀態碼應為 200
    And 會員 "phone-user@example.com" 的手機應為 "0912000010"
    Given 會員 "phone-user@example.com" 已綁定手機 "0912000011"
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000010" 的驗證碼變更手機為 "0912000010"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/invalid-sms-otp"
    And 會員 "phone-user@example.com" 的手機應為 "0912000011"

  Scenario: 新手機已被其他會員綁定回 409，手機不變且不寄信
    Given 系統有一名狀態為 "Active" 的會員 "phone-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "phone-other@example.com" 已綁定手機 "0912000012"
    And 已為手機 "0912000012" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000012" 的驗證碼變更手機為 "0912000012"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/phone-already-bound"
    And 會員 "phone-user@example.com" 的手機應為空
    And 會員 "phone-other@example.com" 的手機應為 "0912000012"
    And "phone-user@example.com" 應收到 0 封主旨為 "您的手機號碼已變更" 的信

  Scenario: 新手機與目前手機相同回 400
    Given 會員 "phone-user@example.com" 已綁定手機 "0912000013"
    And 已為手機 "0912000013" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000013" 的驗證碼變更手機為 "0912000013"
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/phone-unchanged"
    And 會員 "phone-user@example.com" 的手機應為 "0912000013"
    And "phone-user@example.com" 應收到 0 封主旨為 "您的手機號碼已變更" 的信

  Scenario: 註冊時填寫、從未驗證過的手機，可用同一支號碼補驗證
    Given 會員 "phone-user@example.com" 填寫過但未驗證的手機 "0912000018"
    And 已為手機 "0912000018" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000018" 的驗證碼變更手機為 "0912000018"
    Then 回應狀態碼應為 200
    And 會員 "phone-user@example.com" 的手機應為 "0912000018"
    And 會員 "phone-user@example.com" 的手機驗證時間應為目前時間

  Scenario: 用途不是手機驗證的驗證碼不能用來變更手機
    Given 已為手機 "0912000019" 發送用途為 "Login" 的驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000019" 的驗證碼變更手機為 "0912000019"
    Then 回應狀態碼應為 400
    And 會員 "phone-user@example.com" 的手機應為空

  Scenario Outline: 手機格式不合法回 400
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "123456" 變更手機為原樣的 "<手機>"
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

    Examples:
      | 手機            |
      | abc             |
      | 0812345678      |
      | +886912345678   |
      |                 |

  Scenario: 驗證碼格式不合法回 400
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與驗證碼 "12345" 變更手機為 "0912000014"
    Then 回應狀態碼應為 400
    And 回應內容應包含欄位驗證錯誤

  Scenario: 停權會員不能變更手機
    Given 會員 "phone-user@example.com" 已被停權
    And 已為手機 "0912000015" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000015" 的驗證碼變更手機為 "0912000015"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/member-not-active"
    And 會員 "phone-user@example.com" 的手機應為空

  Scenario: 未登入無法變更
    Given 已為手機 "0912000016" 發送驗證碼
    When 匿名使用者以密碼 "P@ssw0rd2026!" 與手機 "0912000016" 的驗證碼變更手機為 "0912000016"
    Then 回應狀態碼應為 401

  Scenario Outline: 第三方 Bearer Token 不可變更手機，即使密碼與驗證碼都正確
    Given 已為手機 "0912000017" 發送驗證碼
    When 會員 "phone-user@example.com" 改以含 "<範疇>" 範疇的 Bearer Token 以密碼 "P@ssw0rd2026!" 與手機 "0912000017" 的驗證碼變更手機為 "0912000017"
    Then 回應狀態碼應為 403
    And 會員 "phone-user@example.com" 的手機應為空

    Examples:
      | 範疇    |
      | profile |
      | openid  |

  Scenario: 別人註冊時填了、但從未驗證的手機，不會擋住真正的擁有者綁定；擁有者驗證後對方的未驗證號碼失效
    Given 系統有一名狀態為 "Active" 的會員 "phone-squatter@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "phone-squatter@example.com" 填寫過但未驗證的手機 "0912000060"
    And 已為手機 "0912000060" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000060" 的驗證碼變更手機為 "0912000060"
    Then 回應狀態碼應為 200
    And 會員 "phone-user@example.com" 的手機應為 "0912000060"
    And 會員 "phone-squatter@example.com" 的手機應為空

  Scenario: 已驗證的手機仍然獨占，後綁者回 409
    Given 系統有一名狀態為 "Active" 的會員 "phone-holder@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "phone-holder@example.com" 已綁定手機 "0912000061"
    And 已為手機 "0912000061" 發送驗證碼
    When 會員 "phone-user@example.com" 以密碼 "P@ssw0rd2026!" 與手機 "0912000061" 的驗證碼變更手機為 "0912000061"
    Then 回應狀態碼應為 409
