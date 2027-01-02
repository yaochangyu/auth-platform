# #230 完整使用場景操作影片完成報告（路線 B）

- **想法工單**：#230
- **規格工單**：#231（[docs/specs/scenario-videos-spec.md](../../specs/scenario-videos-spec.md)）
- **實作工單**：#232（基礎設施與 S1）、#234（S2）、#233（S3 與 S4）、#235（S5 與 S6）、#236（全套整合、README 與手動工作流）
- **完成日期**：2027-01-03

## 交付摘要

1. **隔離錄影基礎設施與導演框架（#232，`85ad5f2`）**：
   - 新增 `docker-compose.record.yml`（疊加 `demo-hub` 與 `identity-api` 種子設定）、`playwright.record.config.ts`（`1280×720`、`workers: 1`、`slowMo: 120`、`video: on`）與 `e2e/support/isolation-guard.ts` `assertRecordIsolation`（強制 `E2E_DEMO_HUB_PORT` 隔離且不可為 `8094`）。
   - 新增 `e2e/scenarios/director.ts` 零入侵頁頂角色／步驟浮標、`e2e/pages/demo-hub-page.ts`、`scripts/build-scenario-index.mjs`（離線 `index.html`）與 `scripts/record-scenarios.mjs`（`npm run record:scenarios`）。
2. **6 支端到端操作影片劇本**：
   - **S1**（#232）：`01-member-lifecycle.scenario.ts` → `01-member-lifecycle.webm`（會員註冊、Mailpit 驗證信、Write-Once 生日、SMSpit OTP 綁定與手機登入）。
   - **S2**（#234，`2309eaf`）：`02-developer-admin-sso-consent.scenario.ts` → `02-developer-admin-sso-consent.webm`（開發者申請應用與欄位 → 管理員審核 → Confidential Client 與雙金鑰輪替 → DemoHub 串接 → 會員逐欄 Consent、UserInfo 與 OAuth Trace → `forum-b` Silent SSO → 會員中心收回與解除連結）。
   - **S3**（#233，`9e097aa`）：`03-field-change-routing.scenario.ts` → `03-field-change-routing.webm`（欄位擴張重審、審核中 Silent SSO、拒絕保留原授權、同意取得新欄位、縮減立即生效）。
   - **S4**（#233，`9e097aa`）：`04-member-security-and-sessions.scenario.ts` → `04-member-security-and-sessions.webm`（2FA 啟用與復原碼、信任裝置、登入紀錄與裝置撤銷、忘記密碼 Security Stamp 401 秒級踢出、密碼到期強制變更）。
   - **S5**（#235，`e3b9c00`）：`05-admin-governance-circuit-breaker.scenario.ts` → `05-admin-governance-circuit-breaker.webm`（退件重送核准、緊急斷路阻斷既有授權與新登入、會員停權復權、稽核日誌、指派撤銷管理員）。
   - **S6**（#235，`e3b9c00`）：`06-employee-openldap-lifecycle.scenario.ts` → `06-employee-openldap-lifecycle.webm`（作廢佔用 Email 建立員工與臨時密碼、首次登入強改密碼、員工畫面限制、重設 LDAP 密碼、停權同步 OpenLDAP `pwdEndTime` 與登入阻斷）。
3. **文件、手動工作流與全套整合（#236，`35cf821`）**：
   - 更新 `README.md` 隔離錄影說明與新增 `.github/workflows/record-scenarios.yml`（`workflow_dispatch` 手動觸發，上傳 14 天 Artifact）。

## 驗證結果

- `#236` 併回前完整回歸：.NET 5 個專案共 **2,322 筆**全數通過、隔離 Playwright E2E **259 passed**、`check-scenarios.sh` 與 `npm run check` 通過。
- 全套 6 支場景隔離錄影實測（`npm run record:scenarios`）：**6 passed (5.0m)**，產出 `01`～`06` 共 6 支 `.webm`（770K～4.2M）與離線 `artifacts/scenario-videos/index.html`。
