# Orca 工單流程：規則、指令與檢查

`CLAUDE.md`「開發流程」的操作手冊，給主對話使用。四個步驟與「決策」在 `CLAUDE.md`，其餘流程規則與指令在這裡。

## 流程規則

### 推進
- 以下步驟都在該單的 worktree 執行，worktree 名稱含單號。
- 步驟 2 取代使用者審核：有問題由 Opus 裁定改法，交步驟 1 的 tab 改完並確認紅燈後進步驟 3。
- 步驟 3 的指令必須寫出 `/implement-spec` 與 `/ponytail`，並限定：只做該單、以該單分支為整合分支、不關單、不併回、不 push、略過內建 code review。
- 步驟 4 的明確缺陷交步驟 3 的 tab 修正，測試通過即可，不需重審。
- 完整測試通過後，併回本機 `main`、刪除 worktree 與分支、關單，都不用問；接著做下一張未被阻擋的單。
- 過程中發現既有問題、缺口（例如後端做了但沒有畫面）或不穩定的測試（先單獨重跑確認），由主對話直接開單並標阻擋關係，事後回報。
- 使用者表示 Claude 額度不足時，步驟 1、3 與缺陷修正改用 Antigravity（Gemini 4 Hydrogen medium），審查與仲裁仍用 Claude Opus。執行中因額度停住時，問使用者要等待或換模型。

### 並行與隔離
- 步驟 1、2 可多張單並行，被阻擋的單也可以先做。
- 步驟 3、4 等阻擋者併回 `main` 後才開始，開始前先把最新的 `main` 併進該單的 worktree（第 6 節）。
- 每個 worktree 的服務 port、`AUTH_NET_PREFIX`、compose 專案名稱都要不同，依第 5 節由單號算出，用完清掉。需要重建容器時直接重建，不用問。

### 必做檢查
- 合併、刪除、關單用第 7 節的腳本整段執行，任何一步失敗就停下；確認 `main` 已含該分支才刪 worktree、關單。
- 每份指令都指定回報檔，以檔案出現判斷完成；回報須如實寫出實際執行的指令與結果。

## 指令慣例

- 範例以 #125、slug `ldap-login` 為例，換成實際單號。每個 Bash 呼叫的變數不會保留，每次都要重新設定。
- `orca-ide` 指令結尾一律加 `</dev/null`，否則在 WSL 會掛住。
- 步驟 2、4 的審查由主對話派子代理，不開 Orca tab（見第 4 節「派審查子代理」）；其餘步驟用 Orca tab。
- Orca tab 以 `orca-ide terminal send` 送指令、以回報檔取結果，不使用 orchestration 的 Run／dispatch（`orca-cli` skill 建議改用 `orchestration send`，本專案不採用）。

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

## 3. 開 tab、啟動 CLI、送指令

步驟 1、3 與仲裁各開新 tab；步驟 4 的缺陷修正沿用步驟 3 的 tab。步驟 2、4 不開 tab。

```bash
orca-ide terminal create --worktree name:125-ldap-login --title "步驟1 BDD" --json </dev/null   # 取 result.terminal.handle
orca-ide terminal send --terminal <handle> --text '<啟動指令>' --enter </dev/null
orca-ide terminal wait --terminal <handle> --for tui-idle --timeout-ms 60000 </dev/null
orca-ide terminal read --terminal <handle> --screen </dev/null
```

| 用途 | 啟動指令 |
|---|---|
| 步驟 1、3、修正 | `claude --dangerously-skip-permissions --model sonnet` |
| 步驟 1、3、修正（使用者表示 Claude 額度不足時） | `agy --dangerously-skip-permissions --model gemini-4-hydrogen-medium` |
| 仲裁 | `claude --dangerously-skip-permissions --model opus` |

畫面停在「信任此資料夾」的詢問時（agy 首次進入新資料夾必定出現），先選信任，看到輸入列後才送指令。

指令寫成**一行**，slash command 放**最前面**（`/implement-spec` 只能由輸入列觸發，寫在句中不會載入）。`--text` 用單引號包住，避免 shell 展開內容。送出後再 `read --screen` 一次，確認已開始執行。

## 4. 指令樣板

每份指令結尾都接上這段「共同結尾」，`<回報檔>` 換成 `.scratch/` 下的檔名（已被 git 忽略）：

> 你只負責這一步，不要當協調者、不要開 Orca tab。不 push、不併回 main、不關單。commit 訊息最後一行是 Bundle: #125，不可有 Co-authored-by。流程外發現的既有問題或缺口寫進回報，不要自行開單。完成後把實際執行的指令、結果（失敗、略過照實寫）、commit 與待決事項寫到 .scratch/<回報檔>.tmp，最後才 mv 成 .scratch/<回報檔>。

| 步驟 | 回報檔 | 指令 |
|---|---|---|
| 1 | `step1.md` | `先讀 CLAUDE.md 與 gh issue view 125 --comments，為 #125 撰寫 BDD 測試案例：後端用 .feature，前端行為用 e2e/ 的 Playwright；API 有變更時先更新 OpenAPI 規格。不寫產品程式。實跑確認每個新案例都因功能未實作而紅燈，不是編譯、環境或步驟錯誤；斷言「不顯示」前先等頁面載入完成，避免假綠。隔離環境：<第 5 節的 export 內容>。` |
| 2 | `step2.md` | `先讀 CLAUDE.md、gh issue view 125 --comments 與 .scratch/step1.md，唯讀審查 #125 的 BDD 案例：對照驗收條件、規格、ADR，找漏測、假綠、假紅與無法落地的步驟。每個問題直接裁定怎麼改；屬於 CLAUDE.md「決策」中須問使用者的，另列並附選項。` |
| 3 | `step3.md` | `/implement-spec 只做 #125，不做其他單。以目前分支為整合分支，不另開整合分支、不開 PR；子代理的 worktree 完成後併回本分支並清除。略過內建的 code-review（第 7 步）。撰寫程式碼必須使用 /ponytail。先讀 CLAUDE.md、gh issue view 125 --comments、.scratch/step1.md 與 .scratch/step2.md。完成後跑完整測試（dotnet test AuthPlatform.slnx 含 E2E.Tests，以及 npm run test:e2e）。隔離環境（含子代理共用，不可同時起兩套，用完清掉）：<第 5 節的 export 內容>。` |
| 4 | `step4.md` | `使用 Skill 工具執行 code-review skill（Matt Pocock 的雙軸審查），固定點為 main，規格為 gh issue view 125 --comments 與其連結的規格文件。只審查，不改程式。把發現分成「明確缺陷」與「涉及決策」；技術作法直接裁定，屬於 CLAUDE.md「決策」中須問使用者的附選項。` |
| 修正 | `fix1.md`、`fix2.md`… | `讀 .scratch/<來源回報檔>，修正其中的 <項目>，使用 /ponytail，跑完整測試（dotnet test AuthPlatform.slnx 含 E2E.Tests，以及 npm run test:e2e）。隔離環境：<第 5 節的 export 內容>。` |
| 仲裁 | `arbitrate1.md`… | `先讀 CLAUDE.md 與 <相關檔案>，針對 <問題> 裁定作法並說明理由，不改檔案。屬於 CLAUDE.md「決策」中須問使用者的，改列選項與建議。` |

步驟 2 有要改的案例時，把 `step2.md` 送回步驟 1 的 tab 修正並重新確認紅燈（用「修正」樣板，但只改測試、不寫產品程式），再進步驟 3。

### 派審查子代理（步驟 2、4）

用 Agent 工具：`subagent_type: general-purpose`、`model: opus`，每次審查都開新的子代理。prompt 用上表的指令加共同結尾，並在最前面加上：

> 工作目錄是 <worktree 絕對路徑>：每個 Bash 指令先 cd 到該目錄，讀檔用絕對路徑，回報檔也寫在該目錄的 .scratch/。除了回報檔，不修改任何檔案。

子代理的工作目錄預設是主 checkout，漏寫這段會審到 `main` 而不是該單的分支。子代理結束會自動通知，不用下面的等待指令；確認回報檔已寫入 worktree，再交給後續步驟的 tab 讀取。

### 等待完成（Orca tab）

回報檔出現才算完成。同名舊檔先刪除再送指令。以背景執行等待：

```bash
timeout 3600 bash -c 'until [ -s "$1" ]; do sleep 15; done' _ <worktree>/.scratch/step3.md
```

逾時（結束碼 124）時用 `terminal read --screen` **讀畫面判斷**是還在執行、等待輸入，還是額度用完；不要用 `quota` 之類的關鍵字比對，程式碼與訊息裡也會出現。額度用完就問使用者要等待或換模型。

讀回報時對照 `git log main..HEAD` 與測試輸出；沒寫實際指令與結果的，退回補跑。步驟 3、修正與第 6 節合併後重跑的回報，還須逐一列出 `IdentityApi.Tests`、`DeveloperApi.Tests`、`AdminApi.Tests`、`E2E.Tests` 與 `npm run test:e2e` 的結果，缺一即退回補跑（步驟 1 依步驟 2 意見只改測試時除外）。

## 5. 隔離環境

`S = 單號 % 128 + 128`，範圍固定在 128～255：port 用 `S00`～`S99`（12800～25599，低於系統隨機埠 32768），網段用 `10.201.S`。不會撞到主目錄的 `10.201.112` 與預設埠，也不會撞到未指定 `LDAP_TEST_PORT_BASE` 時測試預設使用的 26000～31999。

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

- 啟動、執行與關閉 e2e 的指令見 `README.md`「執行瀏覽器端到端測試」。後端測試：`dotnet test AuthPlatform.slnx`。
- `S10`～`S99` 保留給後端測試（`LDAP_TEST_PORT_BASE=${S}10`，完整執行會取到 `${S}95`）；臨時服務只用 `S06`～`S09`，需要更多埠時不與後端測試同時跑。
- 寫進指令樣板時，先把 `N`、`S` 換成實際數字。

## 6. 併入最新的 `main`

步驟 3 開始前，以及併回前 `main` 有前進時執行：

```bash
set -euo pipefail
N=125; SLUG=ldap-login
ROOT=$(git worktree list --porcelain | sed -n '1s/^worktree //p')
git -C "$ROOT/$N-$SLUG" merge main -m "🔀 chore(git)(#$N): 合併 main" -m "Bundle: #$N"
```

衝突時執行 `git -C <worktree> merge --abort`，改請實作 tab 合併並解衝突。併回前才併入 `main` 的，合併後要由實作 tab 重跑完整測試，通過才繼續。

## 7. 併回、清除、關單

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

- `--ff-only` 失敗：`main` 又前進了，回第 6 節先在該單分支併入 `main` 並重跑完整測試，通過後再重試。
- worktree 有未提交的檔案：查清楚是什麼，該 commit 的 commit。不要用 `--force` 或 `branch -D`。
- 已合併但刪除失敗：排除原因後整段重跑（可重複執行）。worktree 已刪、只差關單時，只補跑 `gh issue close`。

主目錄的服務正在執行時，接著在主目錄重建受影響的服務：`docker compose up -d --build <服務>`。
