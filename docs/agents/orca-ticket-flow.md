# Orca 工單流程：本專案的設定

流程規則在全域 `rules/workflow-v2.md`，指令樣板與 Orca 操作在全域 `rules/orca-cli-workers.md`，這裡只放本專案的值與腳本。範例以 #125、slug `ldap-login` 為例，換成實際單號。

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
| `<工單>` | `gh issue view 125 --comments` |
| `<測試寫法>` | `後端用 .feature（BDD），前端行為用 e2e/ 的 Playwright；API 有變更時先更新 OpenAPI 規格` |
| `<完整測試>` | `dotnet test AuthPlatform.slnx -m:1（含 E2E.Tests），以及 npm run test:e2e` |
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

## 7. 變異測試（草案）

驗收 AI Agent 寫的測試：在產品程式裡製造小錯誤，測試沒有失敗就是漏洞。工具是 Stryker.NET（local tool，版本固定在 `.config/dotnet-tools.json`）。

### 何時跑、由誰跑

步驟 4 由**審查者**執行，不由寫測試的人自評。時機是步驟 3 的相關測試通過後、併回前；補了測試要重跑確認。

### 指令

```bash
# 第 4 節的 export 之後
scripts/mutation-test.sh "$(git merge-base main HEAD)"
```

- 只變異基準之後改到的後端產品檔案（整個檔案，含未提交與新檔），自動對應測試專案；沒有後端變更時印出說明並以 0 結束。
- `auth-shared` 會同時跑三個測試專案；`demo-hub` 沒有測試專案，只會印出「略過」，由審查者依下方手動作法驗收。EF Core Migration 是產生的程式，不變異。
- 報告在 `StrykerOutput/<時間>/<專案>/reports/`（不進版控），終端機列出 `Survived`、`NoCoverage`、`Timeout`。
- 放背景執行。concurrency 預設 4（`MUTATION_CONCURRENCY`），每個產品專案逾時 7200 秒（`MUTATION_TIMEOUT`）。
- IdentityApi 全部測試約 5 分鐘，用 `MUTATION_FILTER_IDENTITY` 縮小範圍（`dotnet test --filter` 語法，Reqnroll 的類別名稱來自 Feature 標題）。篩選必須涵蓋所有會走到該檔案的 feature，否則會出現假的 `NoCoverage`。

```bash
MUTATION_FILTER_IDENTITY='FullyQualifiedName~登入失敗指數退避|FullyQualifiedName~重新輸入密碼' scripts/mutation-test.sh "$(git merge-base main HEAD)"
```

實測時間（32 執行緒，concurrency 4）：

| 範圍 | 變異數 | 時間 |
|---|---|---|
| developer-api，#192 的 10 個檔案（181 個測試） | 440 | 18～24 分；主機負載約 20 且關閉變異混合時 48 分 |
| identity-api，`LoginBackoffPolicy.cs`（篩選後 76 個測試） | 13 | 5 分 30 秒 |
| admin-api，`StatusChangeRequestValidator.cs`（篩選後 67 個測試） | 22 | 3 分 50 秒 |

### 通過標準

1. 腳本結束碼 0（未變異的測試有任何失敗會直接中止）。
2. 本單改到的程式行，每個 `Survived`、`NoCoverage` 都已處理：補情境後重跑確認被殺掉，或寫明理由。同檔案內本單沒改到的行只記錄。
3. 每個 `Timeout` 都人工確認（照報告改原始碼、跑該專案測試、還原），確認前不算殺掉。
4. 人工抽驗 2 個變異（1 個已殺掉、1 個存活），結果須與報告一致。
5. 分數只當訊號，不單獨決定放行：低於 80% 時審查者要說明原因。

理由：#192 原有測試 74%，裡面有真漏洞（他人可撤銷 API Key 沒被測到、更新 OAuth 設定清掉 Secret 沒被測到）；補完約 88%，剩下的是等價變異、錯誤訊息文字與啟動組態，訂成硬門檻只會逼出沒有意義的斷言。

**假的「已殺掉」與逾時是實際發生過的**：試跑中有一輪把移除 `MigrateAsync`（手動套用後 181 項全綠）判為已殺掉，並有 10 個逾時，其中 8 個在其他輪次是存活；另有一次 `dotnet test` 整批 180 項瞬間失敗、重跑即通過（原因未查明）。`scripts/stryker-config.json` 因此設 `disable-mix-mutants`（之後一輪未再出現上述誤判，但只驗過一輪）並把 `additional-timeout` 放寬到 30 秒。主機很忙時不要跑；結果可疑就照第 3 點人工確認。

### 存活變異的處理

| 判斷 | 作法 |
|---|---|
| 真漏洞 | 補 BDD 情境（斷言可觀察的行為），重跑確認被殺掉 |
| 等價（行為不可能不同，或程式走不到） | 寫明理由 |
| 不值得測（如錯誤訊息文字、log 文字、由 e2e 涵蓋的啟動組態） | 寫明理由 |
| 產品缺陷 | 回報並另行處理，不在驗收時改產品程式 |

不可為了分數寫沒有意義的斷言，也不可用 `ignore-mutations`、`// Stryker disable` 或排除檔案提高分數。

### 前端與 shell 腳本：手動製造錯誤

Playwright 與 shell 腳本沒有對應的 Stryker 執行器，由審查者手動做，一次只製造一個錯誤：

- 前端：本單每條驗收行為至少 1 個錯誤，合計 3～8 個（反轉條件、拿掉 API 呼叫或事件處理、改掉顯示的欄位）。重建受影響的 web 容器後只跑相關的 spec，必須紅燈。
- shell 腳本：本單新增或修改的每個檢查至少 1 個，至少 2 個（刪掉檢查、反轉條件、改期望值），執行腳本必須非 0 結束。
- 每個做完立即 `git checkout -- <檔案>`，最後 `git status --porcelain` 應無輸出；回報列出改了什麼、哪個測試紅燈。沒有紅燈的比照上表處理。
