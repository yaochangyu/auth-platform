# 程式碼審查標準（CODING_STANDARDS.md）

本文件專供步驟 4 程式碼審查使用；開發流程與指令見 [CLAUDE.md](CLAUDE.md) 與 [orca-ticket-flow.md](docs/agents/orca-ticket-flow.md)。

## 1. 引用通用標準

通用 .NET 規範由 `yaochangyu/api.template` `main` 維護。審查開始前必先執行以下指令取得最新條文與 commit SHA，並於報告記下該 SHA；讀不到時立即停止並回報，不可憑記憶審查：

```bash
gh api repos/yaochangyu/api.template/commits/main --jq '.sha'
gh api repos/yaochangyu/api.template/contents/dotnet-project-template/CODING_STANDARDS.md?ref=main --jq '.content' | base64 -d
```

- **工具接管**：`CS4014`（S4）、`CA2012`（S4）、`CA2254`（L3）、`CA2200`（E2/E3）、`EF1002`／`EF1003`（Q5），以及僅套用 `apps/` 的 `CA2016`（S3）、`CA1849`（S1）已於 `.editorconfig` 設為編譯錯誤，以建置結果為準，不重複人工逐行比對。
- **既有違規**：見 `#214`，未改到的不重複回報；改到的那幾行仍要符合。

## 2. 本專案例外與範圍（超出範圍仍算違規）

- **A1（只限既有程式）**：僅列於既有清單的 Controller 豁免——注入 `DbContext`：`AuditLogsController`、`FailedEmailsController`、`AdminApplicationsController`、`ConsentController`、`SocialIdentitiesController`、`DemoSitesController`、`SiteAuthController`；注入 Repository（含維持既有交易寫法）：`ApplicationsController`、`ApiKeysController`、`OAuthClientController`、`ActivityLogsController`、`AuthController`、`MemberController`。新 Controller 一律不得注入 `DbContext`／`Repository` 或開交易。
- **T1（全專案排除）**：全專案（Repository、既有 Handler 與 `Security/` 服務）一律以 Scoped 直接注入 `DbContext`（跨 `DbContext` 時共用連線），不使用 `IDbContextFactory`，確保稽核、Outbox 與業務變更同交易。
- **A2／T3**：新 Handler 不注入 `DbContext`、不碰 HTTP 型別，資料存取放 Repository，並透過 Repository 的 `BeginTransactionAsync` 開交易；僅既有 Handler（與上方 A1 列明之既有 `developer-api` Controller）豁免直接操作 `DbContext` 與自行開交易。
- **E1**：優先用 `*Result` 回傳；僅允許已有對應 `IExceptionFilter`／中介軟體轉為 `ProblemDetails` 與明確 HTTP 狀態碼的領域例外（如 `LoginBackoffException`、`AuditUnavailableException`、`DirectoryUnavailableException`）使用 `throw`，禁止以一般系統例外表示業務失敗。
- **E7 補充**：新增或變更端點可能回傳的錯誤狀態碼（含 Filter／中介軟體轉出的 429／503），須同步宣告於 Controller `[ProducesResponseType]` 與 OpenAPI 規格；不適用示範工具 `demo-hub`（無 OpenAPI 規格）。
- **T4**：僅限 `CreateEmployeeHandler` 的 OpenLDAP 建立與補償流程；須先鎖列、失敗有配對補償刪除、補償失敗留日誌並有定期比對兜底。
- **M5**：四個服務啟動時無條件執行 `Database.MigrateAsync()` 為現況；新增服務或變更部署策略時須重評。
- **L1**：僅限補償失敗、稽核寫入失敗、降級、清理失敗（如釋放鎖）與影響可用性的限流／容量上限 503 告警，以及外部服務（寄信、簡訊）失敗：傳送元件只拋出不記錄，由接住例外並轉成結果或重試狀態的那一層（Handler／Worker）記唯一一筆不含個資的診斷欄位；一般業務日誌仍判違規。
- **Q6**：固定使用單一資料庫 PostgreSQL，不適用。
- **流程**：API 固定為 API First，測試固定為 BDD（見 [CLAUDE.md](CLAUDE.md)），審查時不逐次詢問。

## 3. 本專案教訓

- **時鐘回撥（#208）**：以 `TimeProvider`／`DateTimeOffset` 計算等待、冷卻或到期並與既有時間戳比較時，須對 `now` 倒退做上界夾制（取原到期時間與 `now + 上限` 較早者）或改用單調時間；僅 `Math.Max(0, ...)` 判不符合（僅用於顯示且不影響放行時不適用）。
- **依語言跳脫（#192）**：將非編譯期常數（使用者輸入、設定、資料庫字串）拼入 Shell／C#／TS／Python／HTML／SQL 模板時，須使用對應語言專屬跳脫函式（處理引號與換行／控制字元）或參數化 API。
- **敏感值保護（#206）**：日誌與錯誤訊息禁含密碼、權杖、驗證碼、金鑰（明文／雜湊／密文）及個資（Email、電話、姓名；ADR-0016 之 `member.email_void` 稽核表除外）；API 回應 DTO 禁含密碼、雜湊、保護密文與未要求揭露的權杖／驗證碼／密鑰，個資僅限 OpenAPI 規格明定且通過權限檢查的欄位。
- **稽核同交易回滾（[ADR-0016](docs/adr/0016-permanent-password-audit-trail.md)）**：須寫入 `audit_logs` 的業務變更應與業務寫入同交易，僅捕捉資料庫例外轉 `503`，不可吞錯或先提交業務再寫稽核（登入失敗計數等防爆破記錄於鎖定提交後另記稽核者除外）。
- **測試實質驗證（#207）**：`.feature`／`e2e/specs/` 須驗證狀態、資料庫／稽核前後值與畫面實際結果（不可只驗狀態碼或單一欄位；`204` 或無本文回應須以後續查詢或資料庫狀態驗證），並依 [orca-ticket-flow.md](docs/agents/orca-ticket-flow.md#7-變異測試) 第 7 節變異測試五條標準驗收。
