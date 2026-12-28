# Orca 工單流程：本專案的設定

流程規則在全域 `rules/workflow-v2.md`，指令樣板與 Orca 操作在全域 `rules/orca-cli-workers.md`，這裡只放本專案的值與腳本（例外：第 7 節的變異測試是本專案的驗收規則）。範例以 #125、slug `ldap-login` 為例，換成實際單號。

## 1. 選單與開單

```bash
gh issue list --label ready-for-agent --state open
gh api repos/{owner}/{repo}/issues/125 --jq .issue_dependencies_summary.blocked_by   # 0 才可進步驟 3
git log main --oneline --grep 'Bundle: #125$'                                        # 已有實作 commit 的單先確認是否已做完，不重做
```

開單與設定阻擋關係的指令見 [`issue-tracker.md`](issue-tracker.md)（Wayfinding operations 的 Blocking）。標籤用 `ready-for-agent`。

## 2. 開 worktree

`--base-branch main` 必填：本機 `main` 常領先 `origin/main`。

```bash
orca-ide worktree create --repo name:auth-platform --name 125-ldap-login --issue 125 \
  --base-branch main --no-parent --json </dev/null
```

路徑為主 checkout 底下的 `125-ldap-login/`，分支名稱由 Orca 加前綴。沒有 `node_modules` 時在 worktree 執行 `npm ci`。

## 3. 樣板要填的值

| 樣板欄位 | 填入 |
|---|---|
| `<主分支>` | `main` |
| `<工單>` | `gh issue view 125 --json title,body,comments` |
| `<測試寫法>` | `後端用 .feature（BDD），前端行為用 e2e/ 的 Playwright；API 有變更時先更新 OpenAPI 規格` |
| `<完整測試>` | `dotnet test AuthPlatform.slnx -m:1（含 E2E.Tests），以及 npm run test:e2e` |
| 步驟 4 審查加做 | `照 docs/agents/orca-ticket-flow.md 第 7 節做變異測試；漏洞交 worktree 對話補測試後重跑確認` |
| `<隔離環境>` | `隔離環境：<第 4 節的 export 內容，N、S 先換成實際數字>，用完清掉` |
| commit 格式 | 共同結尾加上「commit 訊息最後一行是 Bundle: #125」 |

併回前的回報須逐一列出 `IdentityApi.Tests`、`DeveloperApi.Tests`、`AdminApi.Tests`、`E2E.Tests` 與 `npm run test:e2e` 的結果，缺一即退回補跑。

## 4. 隔離環境

`S = 單號 % 128 + 128`，每張單的 port、網段與 compose 專案名稱都不同。範圍固定在 128～255：port 用 `S00`～`S99`（12800～25599，低於系統隨機埠 32768），網段用 `10.201.S`。不會撞到主目錄的 `10.201.112` 與預設埠，也不會撞到未指定 `LDAP_TEST_PORT_BASE` 時測試預設使用的 26000～31999。

```bash
N=125; S=$((N % 128 + 128))
ss -ltnH | grep -E ":${S}[0-9]{2}\b"                                                              # 應無輸出
docker network ls -q | xargs docker network inspect -f '{{range .IPAM.Config}}{{.Subnet}} {{end}}' | grep -E "10\.20[123]\.$S\."   # 應無輸出
```

有輸出代表與另一張單（單號相差 128 的倍數）或殘留環境相撞：自己這張單的殘留就清掉，否則改挑 128～255 中沒人用的數字。

```bash
export E2E_COMPOSE_PROJECT=auth-e2e-$N AUTH_NET_PREFIX=10.201.$S
export E2E_MEMBER_PORT=${S}00 E2E_AUTH_PORT=${S}01 E2E_DEVELOPER_PORT=${S}02 E2E_ADMIN_PORT=${S}03 E2E_MAILPIT_PORT=${S}04 E2E_SMSPIT_PORT=${S}05
export LDAP_TEST_NET_PREFIX_1=10.202.$S LDAP_TEST_NET_PREFIX_2=10.203.$S LDAP_TEST_PORT_BASE=${S}10
```

- `E2E_COMPOSE_PROJECT` 與六個 `E2E_*_PORT` 缺一、或等於主環境的專案名稱／預設埠，Playwright 會在送出請求前中止。
- 啟動、執行與關閉 e2e 的指令見 `README.md`「執行瀏覽器端到端測試」。後端完整測試：`dotnet test AuthPlatform.slnx -m:1`。
- `S10`～`S99` 保留給後端測試（`LDAP_TEST_PORT_BASE=${S}10`，完整執行會取到 `${S}95`）；臨時服務只用 `S06`～`S09`，需要更多埠時不與後端測試同時跑。

## 5. 併入最新的 `main`

步驟 3 開始前，以及併回前執行（`main` 沒前進時合併不會有動作）：

```bash
set -euo pipefail
N=125; SLUG=ldap-login
ROOT=$(git worktree list --porcelain | sed -n '1s/^worktree //p')
git -C "$ROOT/$N-$SLUG" merge main -m "🔀 chore(git)(#$N): 合併 main" -m "Bundle: #$N"
```

併回前合併後，用「併回前」樣板交步驟 3 的 tab 跑完整測試，通過才繼續。

## 6. 併回、清除、關單

整段透過 `bash <<'EOF'` 在獨立子行程執行（`set -euo pipefail` 才會生效），不要接 `| tail`，也不要拆開或改用 `;`、`||` 串接。任何一步失敗就會停下，確認 `main` 已含該分支後才會刪除 worktree 與關單。

```bash
bash <<'EOF'
set -euxo pipefail
N=125; SLUG=ldap-login
ROOT=$(git worktree list --porcelain | sed -n '1s/^worktree //p')
WT=$ROOT/$N-$SLUG
BR=$(git -C "$WT" branch --show-current)
[ -n "$BR" ]
[ "$BR" != main ]
[ "$(git -C "$ROOT" branch --show-current)" = main ]
[ -z "$(git -C "$WT" status --porcelain)" ]
git -C "$ROOT" merge --ff-only "$BR"
git -C "$ROOT" merge-base --is-ancestor "$BR" main
docker compose -p "auth-e2e-$N" -f "$WT/docker-compose.yml" down -v --rmi local
orca-ide worktree rm --worktree "name:$N-$SLUG" --delete-branch --json </dev/null
[ ! -e "$WT" ]
if git -C "$ROOT" show-ref --verify --quiet "refs/heads/$BR"; then git -C "$ROOT" branch -d "$BR"; fi
gh issue close "$N" --comment "已併回本機 main（尚未推送）。"
echo "#$N 完成"
EOF
```

最後沒有印出「#125 完成」就是失敗，看最後一行 `+` 是哪一步，先查原因：

- `--ff-only` 失敗：`main` 又前進了，回第 5 節先在該單分支併入 `main` 並重跑完整測試，通過後再重試。
- worktree 有未提交的檔案：查清楚是什麼，該 commit 的 commit。不要用 `--force` 或 `branch -D`。
- 已合併但刪除失敗：排除原因後整段重跑（可重複執行）。worktree 已刪、只差關單時，只補跑 `gh issue close`。

主目錄的服務正在執行時，接著在主目錄重建受影響的服務：`docker compose up -d --build <服務>`。

## 7. 變異測試

在產品程式裡製造小錯誤，測試沒有失敗就是漏洞。後端用 Stryker.NET（版本固定在 `.config/dotnet-tools.json`），其餘手動做。試跑數據與已知限制見 #207 留言。

步驟 4 由**審查者**在相關測試通過後執行；漏洞由 worktree 對話補測試，審查者重跑確認。先 commit 再開始，還原才不會丟掉修改。

```bash
# 第 4 節的 export 之後；放背景執行
scripts/mutation-test.sh "$(git merge-base main HEAD)"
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

用於前端、shell 腳本、`demo-hub` 與結束碼 3 的後端程式。一次一個，確認紅燈後 `git restore <檔案>`；回報改了什麼、哪個測試紅燈。

- 前端與後端：每條驗收行為至少 1 個，上限 8 個（反轉條件、拿掉 API 呼叫或事件處理、改掉顯示的欄位）；前端須重建受影響的 web 容器，只跑相關的 spec。
- shell 腳本：每個新增或修改的檢查至少 1 個，至少 2 個，腳本必須非 0 結束。
