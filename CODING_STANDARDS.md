# 程式碼審查標準（CODING_STANDARDS.md）

本文件專供步驟 4 程式碼審查使用；開發流程與指令見 [CLAUDE.md](CLAUDE.md) 與 [orca-ticket-flow.md](docs/agents/orca-ticket-flow.md)。

## 1. 引用通用標準

通用 .NET 規範由 `yaochangyu/api.template` `main` 維護。審查開始前必先執行以下指令取得最新條文與 commit SHA，並於報告記下該 SHA；讀不到時立即停止並回報，不可憑記憶審查：

```bash
gh api repos/yaochangyu/api.template/commits/main --jq '.sha'
gh api repos/yaochangyu/api.template/contents/CODING_STANDARDS.md?ref=main --jq '.content' | base64 -d
```

- 對每條適用規則須標明「符合／不符合／不適用／無法判定（寫缺什麼）」。
- **工具接管**：`CS4014`（S4）、`CA2012`（S4）、`CA2254`（L3）、`CA2200`（E2/E3）、`EF1002`／`EF1003`（Q5）已於 `.editorconfig` 設為編譯錯誤，以建置結果為準，不重複人工逐行比對。
- **既有違規**：見 `#214`，未改到的不重複回報；改到的那幾行仍要符合。

## 2. 本專案例外與範圍（超出範圍仍算違規）

- **A1（只限既有程式）**：僅既有的 4 個注入 `DbContext` 的 Controller（`AuditLogsController`、`FailedEmailsController`、`ConsentController`、`SocialIdentitiesController`）與 `developer-api` 4 個注入 Repository 的 Controller；新 Controller 一律不得注入 `DbContext`／`Repository` 或開交易。
- **A2／T1／T3**：新 Handler 不注入 `DbContext`、不碰 HTTP 型別，資料存取放 Repository，並透過 Repository 的 `BeginTransactionAsync` 開交易；僅既有 Handler 豁免直接注入 `DbContext`（排除 T1，含跨 `DbContext` 共用連線）與自行開交易（排除 T3），確保稽核、Outbox 與業務變更同交易。
- **E1**：優先用 `*Result` 回傳；僅允許已有對應 `IExceptionFilter`／中介軟體轉為 `ProblemDetails` 與明確 HTTP 狀態碼的領域例外（如 `LoginBackoffException`、`AuditUnavailableException`、`DirectoryUnavailableException`）使用 `throw`，禁止以一般系統例外表示業務失敗。
- **T4**：僅限 `CreateEmployeeHandler` 的 OpenLDAP 建立與補償流程；須先鎖列、失敗有配對補償刪除、補償失敗留日誌並有定期比對兜底。
- **M5**：四個服務啟動時無條件執行 `Database.MigrateAsync()` 為現況；新增服務或變更部署策略時須重評。
- **L1**：僅限補償失敗、稽核寫入失敗、降級、清理失敗（如釋放鎖）與影響可用性的限流／容量上限 503 告警；一般業務日誌仍判違規。
- **Q6**：固定使用單一資料庫 PostgreSQL，不適用。
- **流程**：API 固定為 API First，測試固定為 BDD（見 [CLAUDE.md](CLAUDE.md)），審查時不逐次詢問。

## 3. 本專案教訓

- **時鐘回撥（#208）**：以 `TimeProvider`／`DateTimeOffset` 計算等待、冷卻或到期並與既有時間戳比較時，須對 `now` 倒退做上界夾制（取原到期時間與 `now + 上限` 較早者）或改用單調時間；僅 `Math.Max(0, ...)` 判不符合（僅用於顯示且不影響放行時不適用）。
- **依語言跳脫（#192）**：將非編譯期常數（使用者輸入、設定、資料庫字串）拼入 Shell／C#／TS／Python／HTML／SQL 模板時，須使用對應語言專屬跳脫函式（處理引號與換行／控制字元）或參數化 API。
- **敏感值保護（#206）**：日誌與錯誤訊息禁含密碼、權杖、驗證碼、金鑰（明文／雜湊／密文）及個資（Email、電話、姓名；ADR-0016 之 `member.email_void` 稽核表除外）；API 回應 DTO 禁含密碼、雜湊、保護密文與未要求揭露的權杖／驗證碼／密鑰，個資僅限 OpenAPI 規格明定且通過權限檢查的欄位。
- **稽核同交易回滾（[ADR-0016](docs/adr/0016-permanent-password-audit-trail.md)）**：須寫入 `audit_logs` 的操作應與業務寫入同交易，僅捕捉資料庫例外轉 `503`，不可吞錯或先提交業務再寫稽核。
- **測試實質驗證（#207）**：`.feature`／`e2e/specs/` 須驗證狀態／資料／畫面實際結果（`204` 或無本文回應須以後續查詢或資料庫狀態驗證），並依 [orca-ticket-flow.md](docs/agents/orca-ticket-flow.md#L79-L105) 第 7 節變異測試五條標準驗收。
