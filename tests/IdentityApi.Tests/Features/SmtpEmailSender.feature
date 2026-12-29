@smtp-email-sender
Feature: SmtpEmailSender 寄信取消與錯誤紀錄
  身為維運人員
  我希望 SmtpEmailSender 在服務停機取消時不要將取消記為寄信錯誤
  以免產生誤報的 Error 日誌

  Scenario: 服務停機取消寄信時，SmtpEmailSender 應拋出 OperationCanceledException 且不記錄 Error 日誌
    Given 一個會在連線後保持靜默等待的本機 SMTP 伺服器
    When 透過 SmtpEmailSender 寄信並在連線建立後觸發停機取消
    Then SmtpEmailSender 應拋出 OperationCanceledException
    And SmtpEmailSender 不應記錄任何 Error 日誌

  Scenario: 非取消原因導致寄信失敗時，SmtpEmailSender 只拋出例外，由呼叫端記唯一一筆日誌
    Given 一個會在連線後立即中斷的本機 SMTP 伺服器
    When 透過 SmtpEmailSender 寄信且未觸發取消
    Then SmtpEmailSender 應拋出寄信失敗例外
    And SmtpEmailSender 不應記錄任何 Error 日誌

  Scenario: 內文夾帶 HTML 標籤的信件仍以純文字寄出
    Given 一個會保存信件內容的本機 SMTP 伺服器
    When 透過 SmtpEmailSender 寄出內文 "您好，應用程式「<html><b>x</b>」已通過審核"
    Then 收到的信件應為純文字

  Scenario: 指定寄件者名稱時以該名稱寄出
    Given 一個會保存信件內容的本機 SMTP 伺服器
    When 透過 SmtpEmailSender 以寄件者名稱 "Auth Platform 審查中心" 寄信
    Then 收到的信件寄件者名稱應為 "Auth Platform 審查中心"

  Scenario: 未指定寄件者名稱時沿用預設名稱
    Given 一個會保存信件內容的本機 SMTP 伺服器
    When 透過 SmtpEmailSender 寄出內文 "一般系統信"
    Then 收到的信件寄件者名稱應為 "1111 人力銀行"

  Scenario Outline: 帳號與密碼都有設定時才向 SMTP 伺服器驗證身分
    Given 一個會保存信件內容的本機 SMTP 伺服器
    When 以帳號 "<帳號>" 與密碼 "<密碼>" 透過 SmtpEmailSender 寄信
    Then SMTP 伺服器<結果>收到身分驗證指令

    Examples:
      | 帳號   | 密碼   | 結果 |
      | mailer | secret | 應   |
      | mailer |        | 不應 |
      |        | secret | 不應 |
