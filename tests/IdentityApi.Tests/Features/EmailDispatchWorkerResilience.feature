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
