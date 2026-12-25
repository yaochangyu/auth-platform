# CLAUDE.md

此檔案為 AI 助理在此專案（`auth-platform`）中協作的指導規範。  
所有回覆使用台灣用語的繁體中文，簡潔明瞭。

---

## 開發流程

指令、送給 tab 的樣板與合併腳本都在 [`docs/agents/orca-ticket-flow.md`](docs/agents/orca-ticket-flow.md)，主對話開始處理工單前先讀。本流程取代全域的 `rules/workflow.md`、`rules/mattpocock-workflow.md` 與 `rules/orca-cli-workers.md` 的派工步驟。

### 角色
- **主對話**只負責協調：開單、建 worktree 與 Orca tab、送指令、等回報檔、合併、關單。不寫產品程式、不做審查。
- **Orca tab 的 agent** 只做指令交代的那一步。skill 由它執行，子代理也由它依 skill 派送，不由主對話派。

### 步驟
新功能或 bug 一律先開單，每張單一個 Orca worktree，名稱含單號。以下步驟都在該 worktree 的 Orca tab 執行：

| 步驟 | 工作 | Orca tab 的模型 |
|---|---|---|
| 1 | 撰寫 BDD 測試案例，實跑確認紅燈 | Claude Sonnet |
| 2 | 審查 BDD 測試案例 | 另開 Claude Opus |
| 3 | 使用 `/implement-spec` 與 `/ponytail` 開發 | Claude Sonnet |
| 4 | 使用 Matt Pocock 的 `/code-review` skill 審查程式碼 | 另開 Claude Opus |

- 使用者表示 Claude 額度不足時，步驟 1、3 與缺陷修正改用 Antigravity（Gemini 4 Hydrogen medium）；步驟 2、4 與仲裁仍用 Claude Opus。執行中因額度停住時，問使用者要等待或換模型。
- 步驟 2 取代使用者審核：有問題由 Opus 裁定修改方式，交步驟 1 的 tab 改完並確認紅燈後進步驟 3，不必等使用者。
- 步驟 3 的指令必須明確寫出 `/implement-spec` 與 `/ponytail`，並限定：只做該單、以該單分支為整合分支、不關單、不併回、不 push、略過內建 code review。只寫「先讀 CLAUDE.md」不夠。
- 步驟 4 的明確缺陷交步驟 3 的 tab 修正，測試通過即可，不需重審。
- 完整測試通過後，併回本機 `main`、刪除 worktree 與分支、關單，都不用問；接著做下一張未被阻擋的單。
- 過程中發現既有問題、缺口（例如後端做了但沒有畫面）或不穩定的測試（先單獨重跑確認），由主對話直接開單並標阻擋關係，事後回報。

### 決策
有疑義時先交 Opus 仲裁（在該單的 Orca tab），不直接問使用者。

- **照仲裁結果做、事後回報**：開哪張單、工作怎麼切、技術作法。
- **才問使用者**：產品行為、安全或風險取捨、難以回復的動作、本來就要使用者選方案的單。push 一律先問。
- 用 `AskUserQuestion` 列選項；使用者常用手機遠端，問之前先發 `PushNotification`。

### 並行與隔離
- 步驟 1、2 可多張單並行，被阻擋的單也可以先做。
- 步驟 3、4 依阻擋關係：阻擋者併回 `main` 後才開始，開始前先把最新的 `main` 併進該單的 worktree。
- 每個 worktree 的服務 port、`AUTH_NET_PREFIX`、compose 專案名稱都要不同，依操作手冊第 5 節的公式由單號算出，用完清掉。需要重建容器時直接重建，不用問。

### 必做檢查
- 合併、刪除、關單用操作手冊第 7 節的腳本整段執行，任何一步失敗就停下；確認 `main` 已含該分支才刪 worktree、關單。
- 每份指令都指定回報檔，以檔案出現判斷完成；回報須如實寫出實際執行的指令與結果。
- commit 訊息最後一行為 `Bundle: #N`，不可有 Co-authored-by（工具預設會加時也要拿掉）。

---

## 專案專屬開發規範（強制遵守）

### 1. 技能呼叫規範
- **實作代碼**：依「開發流程」步驟 3；撰寫程式碼時**必須使用 `/ponytail` skill**（以最簡約、最短、最少依賴且真正可行的最優解實作，拒絕過度設計與非必要樣板）。
- **審核代碼**：依「開發流程」步驟 4，**必須使用 Matt Pocock 的 `/code-review` skill**（雙軸審查：規格 Spec 與代碼標準 Standards）。
- **探索需求**：探索需求時**必須使用** `/grill-with-docs` **skill**，透過嚴格盤問與多面向探討完善規格。
- **規格生成 (`/to-spec`)**：產出 Spec 時，除了發布至 GitHub Issue Tracker（帶 `ready-for-agent` 標籤）外，**必須強制在本地端 `docs/specs/{spec-name}.md` 同步存檔一份**並納入 Git 版本控管。
- **工單拆解 (`/to-tickets`)**：工單發布至 GitHub Issue Tracker（帶 `ready-for-agent` 標籤與 blocking edges），本地鏡像檔依需求記錄。

### 2. 測試開發規範
- **API 測試範疇**：後端 API 的測試**只需要 BDD + WebApplicationFactory + Testcontainers**，以真實 PostgreSQL 容器進行情境整合測試，不撰寫非必要的孤立單元測試。
- **前端測試範疇**：前端行為以 `e2e/` 的 Playwright 在隔離的 compose 專案驗證（用法見 `README.md`）；步驟 1 的前端案例也寫在這裡。
- **強制審核點**：測試案例須先通過「開發流程」步驟 2，方可開始實作。

### 3. 後端開發規範 (ASP.NET Core)
- 參考標準範本：[`yaochangyu/api.template`](https://github.com/yaochangyu/api.template)。
- **執行環境**：.NET 10 (LTS)，目標 Framework 為 `net10.0`。
- **開發模式**：全專案嚴格採用 **API First**，先撰寫 OpenAPI 規格文件，由契約驅動前後端實作。
- **架構風格**：採用 Controller 架構 + Clean Architecture / Service-Repository。
- **資料庫**：PostgreSQL，搭配 EF Core 與 Migration 機制。
- **身分驗證**：HttpOnly Cookie Authentication（主網域 `.1111.com.tw` 共享）。

### 4. 前端開發規範 (Vue 3)
- 前端專案位於 `apps/member-web/`。
- **強制套用 `vue-best-practices` 技能規範**：
  - Composition API + `<script setup lang="ts">`。
  - SFC 結構順序維持 `<script>` → `<template>` → `<style>`。
  - 路由 View 維持薄視圖（Thin Views / Composition Surface），業務 UI 模組化拆為子組件。
  - 狀態與副作用統一抽離至 Composables（如 `useAuth`, `usePasswordReset`, `useVerification`）。
  - 明確 Props/Emits 型別契約，保持最小原始狀態。

### 5. 文件、流程圖與整合 HTML 維護規範
- **詞彙表只維護 `CONTEXT.md`**：新詞與決策寫進它；不要另外建立 `GLOSSARY.md`（`/domain-modeling` skill 預設的檔名在本專案不適用）。
- **核心鐵律（Markdown + 腳本產出）**：所有**流程圖、狀態機圖與整合 HTML** 一律由「**Markdown + 腳本**」自動產生。**Agent 僅維護 Markdown（及 OpenAPI 規格來源檔）**，嚴禁手寫或手改產出物：`docs/diagrams/*.svg`、`docs/specs/auth-platform-all-v1.yaml`、`docs/auth-platform-spec-guide.html`。
- **維護來源檔（Agent 唯一編輯對象）**：
  - 平台導讀與使用場景：`docs/auth-platform-guide.md`（沿用 `/to-html` 規範，首行 `# Title` 與 `> **一句話定位**：` 會自動抽離為頁頂 Masthead；內嵌 `mermaid` 區塊可透過 `<!-- diagram: <id> | <說明> -->` 對應預產 SVG，未對應者自動由 Mermaid 渲染）。
  - 核心狀態機總覽：`docs/state-machines.md`（渲染至整合 HTML「狀態機總覽」分頁，對應 `docs/diagrams/sm-*.svg` 與 `09-admin-status-state-machine.svg`）。
  - 各服務 OpenAPI 3.0 規格：`docs/specs/identity-api-v1.yaml`、`docs/specs/auth-server-v1.yaml`、`docs/specs/developer-api-v1.yaml`、`docs/specs/admin-api-v1.yaml`。
  - 合併 OpenAPI「全部服務合併」完整 API 使用場景：`docs/specs/api-scenarios.md`（嵌入至 `auth-platform-all-v1.yaml` 的 `info.description`）。
- **自動化產出腳本（禁止繞過）**：
  - 預產正交圖表腳本：`scripts/generate-guide-diagrams.mjs`（產出 `01`～`08`、`10`）、`scripts/generate-state-diagrams.mjs`（產出 `sm-01`～`sm-11` 與四狀態 `09`）、`scripts/generate-c4-diagrams.mjs`（產出 `c4-01`～`c4-06`）；依 `diagram-design` 規範使用 CSS 變數且無陰影。若更新或新增圖表，必須通過 `verify_geometry.py` 確認 `0 finding(s)`。
  - 整合建置與配色腳本：`scripts/build-docs.mjs` ＋ `scripts/docs-themes.mjs`（收錄 30 組 `/to-html` 亮／暗雙主題配色，整合 Scalar 預設、Redoc、Stoplight Elements、RapiDoc、Swagger UI）。
- **重新建置指令**：
  - `npm run docs:diagrams`（僅重新由腳本產出全數 SVG 圖表）
  - `npm run docs:build`（依序重產 SVG 圖表、合併 OpenAPI YAML 與編譯整合 HTML）
  - `node scripts/build-docs.mjs --list-themes`（列出全部 30 組配色編號與名稱）
  - `node scripts/build-docs.mjs --theme <id|slug|名稱> [--out <路徑>]`（指定預設主題或輸出位置）

---

## 核心互動原則

1. **決策不得擅自假設**：處理工單時依「開發流程」的「決策」；其他情況（例如探索需求、撰寫規格）凡涉及架構重大分支或未定決策，使用 `AskUserQuestion` 詢問使用者。
2. **計畫書生命週期**（依工單進行的開發以 GitHub Issue 追蹤，不另寫計畫書）：
   - 檔名格式：`{project}-plan.md`，開頭標記時間與進度。
   - 執行時即時更新核取方塊 `- [x]`。
   - 完成後封存至 `.archive/`。

---

## Agent skills

### Issue tracker

GitHub issues tracked via the `gh` CLI. See `docs/agents/issue-tracker.md`.

### Orca 工單流程

主對話的操作手冊：`docs/agents/orca-ticket-flow.md`。

### Domain docs

Single-context documentation layout (`CONTEXT.md` and `docs/adr/` at repo root). See `docs/agents/domain.md`.
