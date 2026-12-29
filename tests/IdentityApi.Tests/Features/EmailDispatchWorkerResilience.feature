@email-dispatch-resilience
Feature: 寄信背景工作韌性
  身為維運人員
  我希望 EmailDispatchWorker 在資料庫發生短暫例外時能捕捉並記錄警告，於下個週期重試
  以免整個 identity-api 服務因未處理例外而停止

  Scenario: 資料庫查詢發生短暫例外時，EmailDispatchWorker 捕捉並記錄警告，不停止服務並在下個週期恢復派發
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "resilience@example.com"，且模擬資料庫對 Outbox 查詢暫時失敗 1 次
    When EmailDispatchWorker 執行輪詢並遭遇資料庫例外
    Then identity-api 服務應維持運作且未觸發停機
    And 呼叫 GET /health 應回應 200
    And 服務日誌應記錄警告並於下個週期重試
    And 寄給 "resilience@example.com" 的 Outbox 信件尚未完成派發
    When 資料庫恢復正常並推進至下一個寄信輪詢週期
    Then 寄給 "resilience@example.com" 的 Outbox 信件應已完成派發

  Scenario: 寄信進行中服務停機時，EmailDispatchWorker 不應記錄警告且該信 RetryCount 仍為 0
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "shutdown@example.com"，且寄信服務會等待停機取消
    When EmailDispatchWorker 進入寄信後立即觸發服務停機
    Then EmailDispatchWorker 不應記錄任何警告日誌
    And 寄給 "shutdown@example.com" 的 Outbox 信件 RetryCount 應仍為 0
    And 寄給 "shutdown@example.com" 的 Outbox 信件 AttemptCount 應仍為 0

  Scenario: 寄出後寫回持續失敗時，EmailDispatchWorker 應依退避與 MaxRetries 停止重寄，不可每 5 秒無限重寄
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "writeback-fail@example.com"，且模擬寄出後寫回持續失敗
    When EmailDispatchWorker 連續輪詢 16 個 5 秒週期
    Then 寄給 "writeback-fail@example.com" 的實際寄信時間點應為第 "0,5,10,20,40" 秒

  Scenario: SMTP 寄信成功後 DisconnectAsync 失敗時，應完成派發且不可重複寄送
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "disconnect-fail@example.com"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段中斷連線
    When EmailDispatchWorker 執行輪詢並在失敗後推進時間至退避週期再次輪詢
    Then 本機 SMTP 伺服器應只收到 1 封信件
    And 寄給 "disconnect-fail@example.com" 的 Outbox 信件應已完成派發
    And 寄給 "disconnect-fail@example.com" 的 Outbox 信件 RetryCount 應為 0

  Scenario: SMTP 寄信成功後 DisconnectAsync 遭遇停機取消時，重啟後不可重複寄送
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "disconnect-cancel@example.com"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段保持靜默
    When EmailDispatchWorker 寄出信件進入 QUIT 階段後觸發停機，並重新啟動新的 EmailDispatchWorker 執行輪詢
    Then 本機 SMTP 伺服器應只收到 1 封信件
    And 寄給 "disconnect-cancel@example.com" 的 Outbox 信件應已完成派發
    And 寄給 "disconnect-cancel@example.com" 的 Outbox 信件 RetryCount 應為 0

  Scenario: SMTP 寄信成功後 DisconnectAsync 逾時時，應完成派發且不可重複寄送
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "disconnect-timeout@example.com"，且本機 SMTP 伺服器在收到信件後於 QUIT 階段保持靜默且 SMTP 逾時為 500 毫秒
    When EmailDispatchWorker 執行輪詢並在失敗後推進時間至退避週期再次輪詢
    Then 本機 SMTP 伺服器應只收到 1 封信件
    And 寄給 "disconnect-timeout@example.com" 的 Outbox 信件應已完成派發
    And 寄給 "disconnect-timeout@example.com" 的 Outbox 信件 RetryCount 應為 0

  Scenario: 寄信成功時，EmailDispatchWorker 與 SmtpEmailSender 日誌不含收件人 Email 與驗證碼，仍能以信件識別碼追查
    Given 獨立資料庫有一筆待派發的含驗證碼 "654321" Outbox 信件給 "privacy-ok@example.com"，且本機 SMTP 伺服器正常收信
    When EmailDispatchWorker 執行一次輪詢派發信件
    Then 寄給 "privacy-ok@example.com" 的 Outbox 信件應已完成派發
    And 寄信成功日誌應包含該封 Outbox 信件的識別碼
    And 寄信相關日誌不應包含 "privacy-ok@example.com" 或 "654321"

  Scenario: 寄信失敗時只由 EmailDispatchWorker 記一筆日誌，日誌與 Outbox 錯誤摘要皆不含收件人 Email 與驗證碼
    Given 獨立資料庫有一筆待派發的含驗證碼 "987654" Outbox 信件給 "privacy-fail@example.com"，且本機 SMTP 伺服器在收件階段回傳含收件人地址的 550 錯誤
    When EmailDispatchWorker 執行一次輪詢派發信件
    Then 寄給 "privacy-fail@example.com" 的 Outbox 信件 RetryCount 應為 1
    And 寄信失敗應只由 Worker 記一筆含信件識別碼的 Error 日誌
    And 寄信失敗日誌屬性 "SmtpStatusCode" 應為 "MailboxUnavailable"
    And 寄信失敗日誌屬性 "SmtpErrorCode" 應為 "RecipientNotAccepted"
    And 寄給 "privacy-fail@example.com" 的 Outbox 錯誤摘要應為 "SmtpCommandException (MailboxUnavailable/RecipientNotAccepted)"
    And 寄信相關日誌不應包含 "privacy-fail@example.com" 或 "987654"

  Scenario: SMTP 伺服器拒絕連線時，失敗日誌帶 Socket 錯誤碼
    Given 獨立資料庫有一筆待派發的 Outbox 信件給 "refused@example.com"，且 SMTP 連接埠無人監聽
    When EmailDispatchWorker 執行一次輪詢派發信件
    Then 寄信失敗應只由 Worker 記一筆含信件識別碼的 Error 日誌
    And 寄信失敗日誌屬性 "SocketErrorCode" 應為 "ConnectionRefused"
    And 寄給 "refused@example.com" 的 Outbox 錯誤摘要應為 "SocketException"
