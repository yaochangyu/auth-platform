# CLAUDE.md

`auth-platform` 的 AI 協作規範。回覆使用台灣用語的繁體中文，簡潔明瞭。

## 開發流程

新功能或 bug 一律先開單，每張單一個 Orca worktree。**主對話處理工單前，必須先讀 [`docs/agents/orca-ticket-flow.md`](docs/agents/orca-ticket-flow.md)**（流程規則、指令、樣板、合併腳本）；它取代全域的 `rules/workflow.md`、`rules/mattpocock-workflow.md` 與 `rules/orca-cli-workers.md` 的派工步驟。

1. **寫測試**：撰寫 BDD 測試案例，實跑確認紅燈。（Orca tab）
2. **審測試**：審查 BDD 測試案例，通過才可實作。（步驟 1 的 tab 派子代理）
3. **開發**：使用 `/implement-spec` 與 `/ponytail`。（Orca tab）
4. **審程式碼**：使用 Matt Pocock 的 `/code-review`。（步驟 3 的 tab 派子代理）

- **主對話**只協調，不寫產品程式、不親自審查：步驟 1、3 與仲裁由它開 Orca tab 並送指令。步驟 2、4 不另開 tab，由它把審查指令送到該單的步驟 1、3 tab；**主對話自己不派審查子代理**。
- **Orca tab 的 agent** 只做指令交代的那一步；審查子代理、skill 與 skill 所需的子代理都由 tab 的主對話執行、派送。
- commit 訊息最後一行為 `Bundle: #N`，不可有 Co-authored-by（工具預設會加時也要拿掉）。

### 模型

| 順序 | 步驟 1、3 與缺陷修正 | 步驟 2、4 審查與仲裁 |
|---|---|---|
| 1 | Claude `sonnet` | Claude `opus` |
| 2 | Antigravity `gemini-4-hydrogen-medium` | Antigravity `gemini-4-neon-medium` |
| 3 | Copilot `claude-sonnet-5.5` | Copilot `claude-opus-5.5` |

前一順位額度不足或無法使用時，由主對話自行換下一個，不用問，事後回報換了什麼；三個順位都不能用時，發 `PushNotification` 告知原因與最早的重置時間，等可用後繼續。Antigravity 只用 Gemini，不用它的 Claude（額度太少）。啟動與切換方式見操作手冊第 3 節。

### 決策
處理工單有疑義時，先交仲裁（在該單的 Orca tab）：

- **照仲裁結果做、事後回報**：開哪張單、工作怎麼切、技術作法。
- **才問使用者**：產品行為、安全或風險取捨、難以回復的動作、本來就要使用者選方案的單。push 一律先問。

工單以外（例如探索需求、撰寫規格），架構重大分支或未定決策一律問使用者。

問使用者時用 `AskUserQuestion` 列選項，並先發 `PushNotification`（使用者常用手機遠端）。

## 開發規範

### 需求與規格
- 探索需求必須使用 `/grill-with-docs`。
- `/to-spec` 的規格發布到 GitHub Issue（標籤 `ready-for-agent`），並同步存檔 `docs/specs/{spec-name}.md` 納入版控。
- `/to-tickets` 的工單發布到 GitHub Issue（標籤 `ready-for-agent`，並標阻擋關係），本地鏡像檔依需求記錄。
- 非工單的多步驟工作才寫計畫書 `{project}-plan.md`：開頭標記時間與進度，執行時即時更新核取方塊，完成後封存至 `.archive/`。

### 測試
- 後端 API 只寫 BDD + WebApplicationFactory + Testcontainers（真實 PostgreSQL）的情境整合測試，不寫非必要的孤立單元測試。
- 前端行為用 `e2e/` 的 Playwright，在隔離的 compose 專案驗證（用法見 `README.md`）。
- **測試時機**：步驟 1、3 與缺陷修正只跑本單相關的測試；完整測試只在併回前跑一次（併入最新 `main` 後，`dotnet test AuthPlatform.slnx -m:1` 加隔離的 `npm run test:e2e`），一次只跑一張單。

### 後端（ASP.NET Core，.NET 10）
- **API First**：先寫 OpenAPI 規格，再由契約驅動前後端實作。
- Controller + Clean Architecture / Service-Repository，參考範本 [`yaochangyu/api.template`](https://github.com/yaochangyu/api.template)。
- PostgreSQL + EF Core Migration。
- 身分驗證用 HttpOnly Cookie（主網域 `.1111.com.tw` 共享）。

### 前端（Vue 3，`apps/member-web/`）
- 必須套用 `vue-best-practices` skill：`<script setup lang="ts">`、SFC 依 `<script>` → `<template>` → `<style>` 排列、Props/Emits 明確型別、最小原始狀態。
- 路由 View 保持薄，業務 UI 拆成子組件，狀態與副作用抽到 Composables（如 `useAuth`）。

### 文件
- 詞彙與領域決策寫進 `CONTEXT.md`，架構決策寫進 `docs/adr/`；不另建 `GLOSSARY.md`（`/domain-modeling` 的預設檔名在本專案不適用）。
- 以下是腳本產出物，嚴禁手改，只改來源（Markdown、OpenAPI 規格、產圖腳本）後執行 `npm run docs:build`：`docs/diagrams/*.svg`、`docs/specs/auth-platform-all-v1.yaml`、`docs/auth-platform-spec-guide.html`。
- 修改流程圖、狀態機、OpenAPI 規格或平台導讀前，先讀 [`docs/agents/docs-maintenance.md`](docs/agents/docs-maintenance.md)（來源檔對照、腳本、圖表檢查）。

## Agent skills

- **Issue tracker**：以 `gh` CLI 操作 GitHub Issues，見 `docs/agents/issue-tracker.md`。
- **Domain docs**：單一 context，`CONTEXT.md` 與 `docs/adr/` 在 repo 根目錄，見 `docs/agents/domain.md`。
