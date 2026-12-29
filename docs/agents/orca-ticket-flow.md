# Orca 工單流程：本專案的設定

流程規則在全域 `rules/workflow-v2.md`，Orca 操作在全域 `rules/orca-cli-workers.md`，本文件只保留本專案的入口腳本、參數、判斷規則與設定值（第 7 節變異測試為本專案驗收規則）。

## 1. 選單與開單

- 以 `gh issue list --label ready-for-agent --state open` 選單，查 `blocked_by` 須為 `0` 才進步驟 3：
  `gh api repos/{owner}/{repo}/issues/<N> --jq .issue_dependencies_summary.blocked_by`
- 先查 `git log main --oneline --grep 'Bundle: #<N>$'`：已有實作 commit 的單先確認是否已做完，不重做。
- 開單與設定阻擋關係見 [`issue-tracker.md`](issue-tracker.md)（Wayfinding operations 的 Blocking），標籤用 `ready-for-agent`。

## 2. 流程腳本入口（`scripts/tickets/`）

執行中的提示詞、啟動紀錄與報告備份統一寫在 `.scratch/`（已於 `.gitignore` 忽略）。所有呼叫 `orca-ide` 的指令皆由腳本處理 `</dev/null` 與回傳檢查。

**一張單的完整順序**：撰寫本單步驟 1 提示詞檔 → `create.sh`（自動抓取工單寫入 `.scratch/issue.md`、寫入 `.scratch/env.sh` 並附加共同規則）→ `dispatch.sh review-test` → `dispatch.sh dev` → `dispatch.sh review-code` → `dispatch.sh fix`（若有缺陷）→ `sync.sh` → `dispatch.sh merge` → `finish.sh`。

| 腳本 | 用途 | 參數 |
|---|---|---|
| `create.sh` | 開立 worktree（`--base-branch main`）、產生 `.scratch/issue.md` 與步驟 1 對話 | `<單號> <slug> <提示詞檔> [--agent <a>] [--model <m>]`（預設 `claude` / `sonnet`） |
| `dispatch.sh` | 對既有 worktree 派工各階段對話（自動寫入 `.scratch/env.sh`） | `<review-test\|dev\|review-code\|fix\|merge> <單號> <wt> [--agent <a>] [--model <m>] [--close <handle>] [--tag <t>] [--note <補充>]` |
| `sync.sh` | 併入最新 `main`；只允許產出物衝突並重建 | `<單號> <wt>` |
| `finish.sh` | 前置檢查、併回本機 `main`、備份報告、清容器、刪 worktree 與分支、關單（不 push） | `<單號> <wt>` |
| `check-scenarios.sh` | 核對本單新增或修改的情境確實有執行且通過（第 8 節） | `<比對基準> <trx\|json\|目錄>...` |
| `env.sh` | 計算單號對應的隔離環境變數（唯一來源） | `<單號>`（`eval "$(scripts/tickets/env.sh <單號>)"`） |
| `lock.sh` | 跨 worktree 排隊鎖（單一鎖檔、匯出關閉常駐編譯器變數、預設逾時 3600 秒） | `<shared\|exclusive> -- <指令...>` |
| `clock-check.sh` | 完整測試前後比對牆鐘與 `/proc/uptime`（差 > 2 秒標明但不中止） | `<start\|check> <狀態檔>` |

- 沒有 `node_modules` 時在 worktree 執行 `npm ci`（commit 前檢查需要）。
- `dispatch.sh` 預設模型：`review-test`、`review-code` 為 `claude` / `opus`；`dev`、`fix`、`merge` 為 `claude` / `sonnet`。

## 3. 本專案的值與判斷規則

| 欄位 | 本專案的值 |
|---|---|
| `<主分支>` | `main`（本機 `main` 常領先 `origin/main`） |
| `<工單>` | `gh issue view <N> --json title,body,comments`（這台不加 `--comments`） |
| `<測試寫法>` | 後端用 `.feature`（BDD），前端行為用 `e2e/` 的 Playwright；API 有變更時先更新 OpenAPI 規格 |
| `<完整測試>` | `dotnet test AuthPlatform.slnx -m:1`（含 `E2E.Tests`），以及隔離的 `npm run test:e2e`；併回前須照第 8 節加 trx 參數，否則 `finish.sh` 找不到結果檔 |
| 步驟 4 審查加做 | 依 [`CODING_STANDARDS.md`](../../CODING_STANDARDS.md) 審查，並照本文件第 7 節做變異測試；漏洞交 worktree 對話補測試後重跑確認 |
| commit 格式 | 最後一行是 `Bundle: #<N>`，不可有 `Co-authored-by` |

- **併回前報告（`.scratch/merge.md`）**：開頭 10 行內摘要須嚴格照以下格式（`finish.sh` 會自動驗證），缺一或任一失敗即退回重跑：
  ```text
  結論：通過
  Commit: <HEAD SHA>
  IdentityApi.Tests: <N> 通過, 0 失敗, <N> 略過
  DeveloperApi.Tests: <N> 通過, 0 失敗, <N> 略過
  AdminApi.Tests: <N> 通過, 0 失敗, <N> 略過
  DemoHub.Tests: <N> 通過, 0 失敗, <N> 略過
  E2E.Tests: <N> 通過, 0 失敗, <N> 略過
  npm run test:e2e: <N> 通過, 0 失敗, <N> 略過
  ```

## 4. 隔離環境與排隊鎖

- 隔離環境一律透過 `scripts/tickets/env.sh <單號>` 產生（或由 `create.sh` / `dispatch.sh` 寫入 `.scratch/env.sh`），避免與主環境（`8080`、`8091`～`8093`、`8025`、`8026`、`10.201.112`）或同餘（`單號 % 128` 相同）的殘留環境相撞。
- 診斷撞埠／撞網段：`ss -ltnH | grep -E ":${S}[0-9]{2}\b"`、`docker network ls -q | xargs docker network inspect -f '{{.Name}} {{range .IPAM.Config}}{{.Subnet}}{{end}}'`。相撞時先清該單殘留環境，或暫時改挑 `128`～`255` 沒人用的數字作為 `S`。
- `E2E_COMPOSE_PROJECT` 與六個 `E2E_*_PORT` 缺一或與主環境重複時，Playwright 會在送出請求前中止；用法見 `README.md`「執行瀏覽器端到端測試」。
- `S10`～`S99` 保留給後端測試（`LDAP_TEST_PORT_BASE=${S}10`，完整執行會取到 `${S}95`）；臨時服務只用 `S06`～`S09`。
- 排隊鎖模式：後端測試與 compose 啟停用 `shared`（可彼此並行，等 `exclusive` 結束）；瀏覽器測試（`npm run test:e2e`）與變異測試（`scripts/mutation-test.sh`）用 `exclusive`，錯開 Docker 網路變動造成的 `net::ERR_NETWORK_CHANGED`。

## 5. 併入最新的 `main`

- 步驟 3 開始前與併回前執行 `scripts/tickets/sync.sh <單號> <worktree名稱>`（`main` 沒前進時不會有動作）。
- 只允許 `npm run docs:build` 產出物（`docs/auth-platform-spec-guide.html`、`docs/specs/auth-platform-all-v1.yaml`、`docs/diagrams/*.svg`）自動取 `theirs` 後重建並提交；併回前同步後須重跑完整測試。
- 一般檔案衝突時保留合併中狀態並中止，擇一處置：手動解衝突 → `git -C "$WT" add <檔案>` → `npm --prefix "$WT" run docs:build`（若改到文件）→ `git -C "$WT" commit`；或取消合併 `git -C "$WT" merge --abort`。

## 6. 併回、清除、關單

- 執行 `scripts/tickets/finish.sh <單號> <worktree名稱>`。任一前置檢查失敗（`merge.md` 缺失／結論非整行「通過」／缺組／失敗數非 0／`Commit` 不符 `HEAD`、worktree 不乾淨、主目錄已追蹤檔不乾淨、主目錄不在 `main`、`main` 已前進、情境執行核對未通過）即中止，不改動 `main`、worktree、分支、容器與工單。
- `--ff-only` 或 `main` 已前進：先執行 `sync.sh` 並重跑完整測試後再試。
- worktree 有未提交檔案：查明後處理，不用 `--force` 或 `branch -D`。
- 已合併但清除失敗：排除原因後可重跑 `finish.sh`；worktree 已刪只差關單時，補跑：
  `gh issue close "$N" --repo yaochangyu/auth-platform --comment "已併回本機 main（尚未推送）。"`
- 主目錄的服務正在執行時，併回後在主目錄重建受影響的服務：`docker compose up -d --build <服務>`。

## 7. 變異測試

在產品程式裡製造小錯誤，測試沒有失敗就是漏洞。後端用 Stryker.NET（版本固定在 `.config/dotnet-tools.json`），其餘手動做。試跑數據與已知限制見 #207 留言。

步驟 4 由**審查者**在相關測試通過後執行；漏洞由 worktree 對話補測試，審查者重跑確認。先 commit 再開始，還原才不會丟掉修改。

```bash
# 先載入隔離環境（eval "$(scripts/tickets/env.sh <單號>)"）；透過排隊鎖執行
scripts/tickets/lock.sh exclusive -- scripts/mutation-test.sh "$(git merge-base main HEAD)"
```

- 只變異本單改到的行（含未提交與新檔）。環境變數與結束碼見腳本開頭；報告在 `StrykerOutput/`。
- 改到 `identity-api` 或 `auth-shared` 時設定 `MUTATION_FILTER_IDENTITY`／`MUTATION_FILTER_SHARED`，涵蓋所有會走到該檔案的 feature；太窄會出現假的 `NoCoverage`。

### 通過標準

1. 結束碼 0。結束碼 3 代表有改動沒有結論：照下方手動作法驗收，不算通過也不算失敗。
2. 每個 `Survived`、`NoCoverage` 都已補 BDD 情境並重跑確認，或寫明是等價（行為不可能不同、程式走不到）還是不值得測。「目前沒有情境會觸發」不是理由。
3. 每個 `Timeout` 都手動確認：照報告改原始碼、跑該專案測試、還原。
4. 另抽驗 1 個已殺掉、1 個存活，須與報告一致；不一致就整份不採用。
5. 分數低於 80% 時說明原因，不設硬門檻。不可為了分數寫沒有意義的斷言，也不可用 `// Stryker disable` 或排除檔案。

發現產品缺陷時回報，另行處理。

### 手動製造錯誤

用於前端、shell 腳本與結束碼 3 的後端程式。一次一個，確認紅燈後 `git restore <檔案>`；回報改了什麼、哪個測試紅燈。

- 前端與後端：每條驗收行為至少 1 個，上限 8 個（反轉條件、拿掉 API 呼叫或事件處理、改掉顯示的欄位）；前端須重建受影響的 web 容器，只跑相關的 spec。
- shell 腳本：每個新增或修改的檢查至少 1 個，至少 2 個，腳本必須非 0 結束。

## 8. 情境執行核對

回報「全部通過」前，要證明本單的新情境真的跑過（#214 曾因篩選關鍵字差一個字而從未執行）。`dotnet test` 篩不到任何測試時結束碼仍是 `0`。

```bash
git commit ...                       # 1. 先 commit 再跑測試
rm -rf .scratch/trx test-results/results.json
dotnet test ... --logger trx --results-directory .scratch/trx   # 不可加 --no-build、不指定 LogFileName
scripts/tickets/check-scenarios.sh main .scratch/trx            # 有改 e2e/specs 時再加 test-results/results.json
# 有改 e2e/specs：核對前先 source .scratch/env.sh（腳本要向 Playwright 取清單）
# 只跑 Playwright、沒有 trx 時：只傳 test-results/results.json
```

- 範圍是 `merge-base(main, HEAD)..HEAD`：`.feature` 以情境為單位（Feature 標題、標籤、Background 變動時整個檔案）；`e2e/specs/*.spec.ts` 以檔案為單位。
- 非 0 結束：缺少、略過、失敗、Outline 列數不足、後端或 Playwright 任一邊執行數 0、同一檔案內情境重名、`e2e/specs/` 下非 `.spec.ts` 的測試檔、大寫 `.FEATURE`、結果檔損毀、不存在或早於 `HEAD`、`apps/` `tests/` `e2e/` 有未提交變更、認不得的 Gherkin 語法（含 `# language:`、`Example:`、`Scenarios:`）。
- 失敗後重跑：舊 trx 的「失敗」仍會計入，先移到 `.scratch/trx-1/` 保存再重跑。
- `finish.sh` 併回前以 worktree 內的腳本再核對一次，需要 `.scratch/trx/` 與 `test-results/results.json` 都存在（併回前的完整測試會產生）。
- 偵測不到：`[Fact]`／`[Theory]` 測試、只改步驟 `.cs`、只改 `e2e/pages`／`e2e/support`、刪除的情境。
