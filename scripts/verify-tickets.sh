#!/usr/bin/env bash
# 驗證 scripts/tickets/ 工單流程腳本（#212）。
# 全部在暫存 git repo 內以假的 orca-ide、gh、docker 執行，不碰真實的 Orca、GitHub、Docker 與主環境。
# 用法：bash scripts/verify-tickets.sh
set -uo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE ORCA_CLI_COMMAND
export GIT_AUTHOR_NAME=verify GIT_AUTHOR_EMAIL=verify@example.invalid
export GIT_COMMITTER_NAME=verify GIT_COMMITTER_EMAIL=verify@example.invalid

TICKETS_DIR=$ROOT/scripts/tickets

report() { # <結果 0/1> <名稱> <輸出>
  if [ "$1" = 0 ]; then
    PASSED=$((PASSED + 1)); echo "PASS  $2"
  else
    FAILED=$((FAILED + 1)); echo "FAIL  $2"; printf '%s\n' "$3" | tail -n 8 | sed 's/^/      | /'
  fi
}

allow() { # <名稱> <指令...>
  local name=$1 out rc; shift
  out=$("$@" 2>&1); rc=$?
  report "$((rc != 0))" "$name" "rc=$rc $out"
}

block() { # <名稱> <輸出須符合的樣式> <指令...>：須失敗，且是因為指定原因
  local name=$1 pattern=$2 out rc; shift 2
  out=$("$@" 2>&1); rc=$?
  if [ "$rc" != 0 ] && grep -qE "$pattern" <<<"$out"; then rc=0; else out="rc=$rc $out"; rc=1; fi
  report "$rc" "$name" "$out"
}

wait_for_file() {
  local f=$1 i=0
  while [ ! -f "$f" ] && [ "$i" -lt 100 ]; do sleep 0.05; i=$((i + 1)); done
  [ -f "$f" ]
}

# 建立最小暫存 repo 與假工具（orca-ide、gh、docker、git wrap）
setup_sandbox() {
  local seg=$1
  local repo=$seg/repo
  local bin=$seg/bin
  local calls=$seg/calls
  mkdir -p "$repo" "$bin" "$calls"

  git init -q -b main "$repo"
  mkdir -p "$repo/docs/specs" "$repo/docs/diagrams" "$repo/scripts"
  printf 'services:\n  identity-api:\n    image: scratch\n' >"$repo/docker-compose.yml"
  printf '{"name":"verify","private":true,"scripts":{"docs:build":"printf '\''<html>rebuilt</html>\\n'\'' > docs/auth-platform-spec-guide.html && printf '\''<svg>rebuilt</svg>\\n'\'' > docs/diagrams/01-system-topology.svg"}}\n' >"$repo/package.json"
  printf '<html>old</html>\n' >"$repo/docs/auth-platform-spec-guide.html"
  printf '<svg>old</svg>\n' >"$repo/docs/diagrams/01-system-topology.svg"
  printf 'openapi: 3.0.0\n' >"$repo/docs/specs/auth-platform-all-v1.yaml"
  printf '.scratch/\n' >"$repo/.gitignore"
  if [ -d "$TICKETS_DIR" ]; then
    cp -a "$TICKETS_DIR" "$repo/scripts/tickets"
  fi
  git -C "$repo" add -A
  git -C "$repo" commit -q -m "base"

  # 假的 orca-ide：支援 worktree create / agent launch / terminal close / worktree rm
  cat >"$bin/orca-ide" <<'EOF'
#!/usr/bin/env bash
set -euo pipefail
CALLS="${FAKE_CALLS_DIR:?}"
printf '%s\n' "$*" >>"$CALLS/orca-ide.log"
REPO_ROOT="${FAKE_REPO_ROOT:?}"

cmd="${1:-} ${2:-}"
case "$cmd" in
  "worktree create")
    name=""
    while [ $# -gt 0 ]; do
      case "$1" in
        --name) name=$2; shift 2 ;;
        *) shift ;;
      esac
    done
    [ -n "$name" ] || { echo '{"ok":false,"error":"missing --name"}'; exit 1; }
    win_path="\\\\wsl.localhost\\Ubuntu${REPO_ROOT//\//\\}\\$name"
    win_json=${win_path//\\/\\\\}
    case "${FAKE_ORCA_CREATE_MODE:-ok}" in
      fail)
        printf '{"ok":false,"error":"simulated create failure"}\n'
        exit 0 ;;
      no-handle)
        git -C "$REPO_ROOT" worktree add -q "$REPO_ROOT/$name" -b "yaochangyu/$name" main
        printf '{"ok":true,"result":{"worktree":{"path":"%s"},"launch":{"outcome":{},"prompt":{"delivery":"submit","outcome":"failed"}}}}\n' "$win_json"
        exit 0 ;;
      prompt-failed)
        git -C "$REPO_ROOT" worktree add -q "$REPO_ROOT/$name" -b "yaochangyu/$name" main
        printf '{"ok":true,"result":{"worktree":{"path":"%s"},"launch":{"outcome":{"kind":"terminal","handle":"term-create"},"prompt":{"delivery":"submit","outcome":"failed"}}}}\n' "$win_json"
        exit 0 ;;
      no-dir)
        printf '{"id":"fake-create","ok":true,"result":{"worktree":{"path":"%s"},"launch":{"outcome":{"kind":"terminal","handle":"term-create","paneKey":"p1"},"receipt":{"mode":"terminal","detail":"ok"},"prompt":{"delivery":"submit","outcome":"handed-to-terminal"}}}}\n' "$win_json"
        exit 0 ;;
    esac
    git -C "$REPO_ROOT" worktree add -q "$REPO_ROOT/$name" -b "yaochangyu/$name" main
    printf '{"id":"fake-create","ok":true,"result":{"worktree":{"path":"%s"},"launch":{"outcome":{"kind":"terminal","handle":"term-create","paneKey":"p1"},"receipt":{"mode":"terminal","detail":"ok"},"prompt":{"delivery":"submit","outcome":"handed-to-terminal"}}}}\n' "$win_json"
    ;;
  "agent launch")
    case "${FAKE_ORCA_LAUNCH_MODE:-ok}" in
      fail)
        printf '{"ok":false,"error":"simulated launch failure"}\n'
        exit 0 ;;
      no-handle)
        printf '{"ok":true,"result":{"outcome":{"kind":"terminal"},"prompt":{"delivery":"submit","outcome":"failed"}}}\n'
        exit 0 ;;
      prompt-failed)
        printf '{"ok":true,"result":{"outcome":{"kind":"terminal","handle":"term-launch"},"prompt":{"delivery":"submit","outcome":"failed"}}}\n'
        exit 0 ;;
      non-json)
        printf 'orca-wsl-bridge.ps1 : InvalidArgument\n'
        exit 0 ;;
    esac
    printf '{"id":"fake-launch","ok":true,"result":{"outcome":{"kind":"terminal","handle":"term-launch","paneKey":"p2"},"receipt":{"mode":"terminal","detail":"ok"},"prompt":{"delivery":"submit","outcome":"handed-to-terminal"}}}\n'
    ;;
  "terminal close")
    printf '{"ok":true,"ptyKilled":true}\n'
    ;;
  "worktree rm")
    wt=""
    del=0
    while [ $# -gt 0 ]; do
      case "$1" in
        --worktree) wt=${2#name:}; shift 2 ;;
        --delete-branch) del=1; shift ;;
        *) shift ;;
      esac
    done
    br=$(git -C "$REPO_ROOT/$wt" branch --show-current 2>/dev/null || true)
    git -C "$REPO_ROOT" worktree remove --force "$REPO_ROOT/$wt"
    if [ "$del" = 1 ] && [ "${FAKE_ORCA_RM_KEEP_BRANCH:-0}" != 1 ] && [ -n "$br" ]; then
      git -C "$REPO_ROOT" branch -D "$br" >/dev/null 2>&1 || true
    fi
    printf '{"ok":true}\n'
    ;;
  *)
    echo "unexpected orca-ide args: $*" >&2
    exit 1
    ;;
esac
EOF

  # 假的 gh：記錄參數，支援 issue view
  cat >"$bin/gh" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"${FAKE_CALLS_DIR:?}/gh.log"
if [ "${1:-} ${2:-}" = "issue view" ]; then
  if [ "${FAKE_GH_ISSUE_MODE:-ok}" = "fail" ]; then
    echo "gh: issue not found" >&2
    exit 1
  fi
  printf '{"title":"測試工單標題","body":"測試工單內容","comments":[{"body":"主對話裁定"}]}\n'
  exit 0
fi
echo "closed"
EOF

  # 假的 docker：記錄參數
  cat >"$bin/docker" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"${FAKE_CALLS_DIR:?}/docker.log"
EOF

  # 包一層 git 記錄是否曾呼叫 git push（不阻擋其他 git 操作）
  local real_git
  real_git=$(command -v git)
  cat >"$bin/git" <<EOF
#!/usr/bin/env bash
for arg in "\$@"; do
  if [ "\$arg" = "push" ]; then
    printf '%s\n' "\$*" >>"\${FAKE_CALLS_DIR:?}/git-push.log"
  fi
done
exec "$real_git" "\$@"
EOF

  chmod +x "$bin/orca-ide" "$bin/gh" "$bin/docker" "$bin/git"
}

seg_lifecycle() {
  echo "== 完整生命週期（開立 → 派工 → 同步 → 併回清除）"
  setup_sandbox "$SEG"
  local repo=$SEG/repo
  local calls=$SEG/calls
  export PATH="$SEG/bin:$PATH"
  export ORCA_CLI_COMMAND="$SEG/bin/orca-ide"
  export FAKE_CALLS_DIR="$calls"
  export FAKE_REPO_ROOT="$repo"

  local tdir="$repo/scripts/tickets"
  local prompt_file="$SEG/init-prompt.txt"
  echo "步驟 1 測試提示詞" >"$prompt_file"

  # 1. create.sh 與失敗模式（含 gh 失敗中止、提示詞必填、忽略 REPO、prompt-failed）
  block "create.sh 省略提示詞檔時非 0 結束" '用法|提示詞' "$tdir/create.sh" 213 no-prompt
  block "create.sh 傳 - 時非 0 結束" '提示詞|不存在|找不到' "$tdir/create.sh" 213 dash-prompt -
  local empty_prompt="$SEG/empty-prompt.txt"
  : >"$empty_prompt"
  block "create.sh 空提示詞檔時非 0 結束" '空白|空|提示詞' "$tdir/create.sh" 213 empty-wt "$empty_prompt"
  rm -f "$calls/orca-ide.log"
  block "create.sh gh 失敗時在建 worktree 前中止" 'gh|工單|issue' \
    env FAKE_GH_ISSUE_MODE=fail "$tdir/create.sh" 213 gh-fail "$prompt_file"
  allow "create.sh gh 失敗時未呼叫 orca-ide" test ! -e "$calls/orca-ide.log"
  block "create.sh 回應 ok=false 時非 0 結束" 'ok|false|失敗|error' \
    env FAKE_ORCA_CREATE_MODE=fail "$tdir/create.sh" 213 fail-wt "$prompt_file"
  block "create.sh 回應缺 handle 時非 0 結束" 'handle|啟動|失敗' \
    env FAKE_ORCA_CREATE_MODE=no-handle "$tdir/create.sh" 214 nohandle-wt "$prompt_file"
  block "create.sh 回應 prompt.outcome 非 handed-to-terminal 時非 0 結束" 'outcome|prompt|送達|handed-to-terminal' \
    env FAKE_ORCA_CREATE_MODE=prompt-failed "$tdir/create.sh" 215 pfail-wt "$prompt_file"
  block "create.sh worktree 目錄不存在時非 0 結束" '找不到|不存在|worktree' \
    env FAKE_ORCA_CREATE_MODE=no-dir "$tdir/create.sh" 216 nodir-wt "$prompt_file"

  rm -f "$calls/orca-ide.log"
  local cwd="$SEG/create-cwd"
  mkdir -p "$cwd"
  local create_out="" create_rc=0
  create_out=$(cd "$cwd" && env REPO=wrong-repo "$tdir/create.sh" 212 ticket-scripts "$prompt_file" 2>&1) || create_rc=$?
  report "$((create_rc != 0))" "create.sh 建立 worktree 與初始對話（忽略外部 REPO）" "rc=$create_rc $create_out"
  local ok_count
  ok_count=$(grep -c '^ok ' <<<"$create_out" || true)
  allow "create.sh 成功時只印一行 ok 且含 Linux 路徑與 handle" bash -c \
    "[ '$ok_count' -eq 1 ] && grep -qE '^ok path=$repo/212-ticket-scripts handle=term-create$' <<<\"\$1\"" _ "$create_out"
  allow "create.sh 不在目前目錄建立任何檔案或資料夾" test -z "$(ls -A "$cwd")"
  allow "create.sh 傳送正確 orca-ide 參數（含固定 repo 名與共同規則）" bash -c \
    "grep -qE '^worktree create --repo name:repo --name 212-ticket-scripts .*--issue 212 .*--base-branch main .*--agent claude .*--model sonnet' '$calls/orca-ide.log' && grep -q '不使用互動提問工具' '$calls/orca-ide.log'"
  allow "create.sh 產出紀錄於 .scratch" test -f "$repo/.scratch/tickets/212-create.json"

  local wt="$repo/212-ticket-scripts"
  if [ ! -d "$wt" ]; then
    report 1 "worktree 目錄已建立" "找不到 $wt"
    return
  fi
  report 0 "worktree 目錄已建立" ""
  allow "create.sh 產生 .scratch/issue.md 與 .scratch/env.sh" bash -c \
    "grep -q '測試工單標題' '$wt/.scratch/issue.md' && grep -q 'E2E_COMPOSE_PROJECT=auth-e2e-212' '$wt/.scratch/env.sh'"

  # 2. dispatch.sh 五個階段與啟動失敗模式
  block "dispatch.sh 回應 ok=false 時非 0 結束" 'ok|false|失敗|error' \
    env FAKE_ORCA_LAUNCH_MODE=fail "$tdir/dispatch.sh" dev 212 212-ticket-scripts
  block "dispatch.sh 回應缺 handle 時非 0 結束" 'handle|啟動|失敗' \
    env FAKE_ORCA_LAUNCH_MODE=no-handle "$tdir/dispatch.sh" dev 212 212-ticket-scripts
  block "dispatch.sh 回應 prompt.outcome 非 handed-to-terminal 時非 0 結束" 'outcome|prompt|送達|handed-to-terminal' \
    env FAKE_ORCA_LAUNCH_MODE=prompt-failed "$tdir/dispatch.sh" dev 212 212-ticket-scripts
  block "dispatch.sh 回應非 JSON 時非 0 結束" 'JSON|json|解析|啟動|失敗' \
    env FAKE_ORCA_LAUNCH_MODE=non-json "$tdir/dispatch.sh" dev 212 212-ticket-scripts

  rm -f "$calls/orca-ide.log"
  allow "dispatch.sh review-test（預設 opus）" "$tdir/dispatch.sh" review-test 212 212-ticket-scripts --note "檢查邊界"
  allow "review-test 傳送 --model opus" grep -qE '^agent launch .*--worktree name:212-ticket-scripts .*--model opus' "$calls/orca-ide.log"
  allow "review-test 提示詞含 10 行內摘要、source .scratch/env.sh 與 lock.sh shared" bash -c \
    "grep -q '10 行內摘要' '$wt/.scratch/prompt-review-test.txt' && grep -q 'source .scratch/env.sh' '$wt/.scratch/prompt-review-test.txt' && grep -qE 'lock\\.sh[[:space:]]+shared' '$wt/.scratch/prompt-review-test.txt'"

  rm -f "$calls/orca-ide.log"
  allow "dispatch.sh dev（預設 sonnet）" "$tdir/dispatch.sh" dev 212 212-ticket-scripts
  allow "dev 傳送 --model sonnet" grep -qE '^agent launch .*--worktree name:212-ticket-scripts .*--model sonnet' "$calls/orca-ide.log"
  allow "dev 產生提示詞與啟動紀錄" test -f "$wt/.scratch/prompt-dev.txt" -a -f "$wt/.scratch/dev-launch.json"
  allow "dev 提示詞含 lock.sh shared、source .scratch/env.sh 與防錯規則" bash -c \
    "grep -qE 'lock\\.sh[[:space:]]+shared' '$wt/.scratch/prompt-dev.txt' && grep -q 'source .scratch/env.sh' '$wt/.scratch/prompt-dev.txt' && grep -q '互動提問' '$wt/.scratch/prompt-dev.txt' && grep -q 'git stash' '$wt/.scratch/prompt-dev.txt' && grep -q 'npm ci' '$wt/.scratch/prompt-dev.txt' && grep -q '功能未實作' '$wt/.scratch/prompt-dev.txt' && grep -q '不自行開單' '$wt/.scratch/prompt-dev.txt'"

  rm -f "$calls/orca-ide.log"
  allow "dispatch.sh review-code（預設 opus，含變異測試）" "$tdir/dispatch.sh" review-code 212 212-ticket-scripts
  allow "review-code 傳送 --model opus" grep -qE '^agent launch .*--worktree name:212-ticket-scripts .*--model opus' "$calls/orca-ide.log"
  allow "review-code 提示詞含 mutation-test.sh、lock.sh exclusive、source .scratch/env.sh 與明確缺陷區分" bash -c \
    "grep -q 'mutation-test\\.sh' '$wt/.scratch/prompt-review-code.txt' && grep -qE 'lock\\.sh[[:space:]]+exclusive' '$wt/.scratch/prompt-review-code.txt' && grep -q 'source .scratch/env.sh' '$wt/.scratch/prompt-review-code.txt' && grep -q '明確缺陷' '$wt/.scratch/prompt-review-code.txt' && grep -q '用完清掉' '$wt/.scratch/prompt-review-code.txt'"

  rm -f "$calls/orca-ide.log"
  allow "dispatch.sh fix（關閉舊 terminal，支援指定模型）" "$tdir/dispatch.sh" fix 212 212-ticket-scripts --close term-launch --tag fix1 --agent antigravity --model gemini-4-hydrogen-medium --note "修 #1"
  allow "fix 先關閉舊 terminal" grep -q '^terminal close --terminal term-launch' "$calls/orca-ide.log"
  allow "fix 使用指定 agent 與 model" grep -qE '^agent launch --agent antigravity .*--model gemini-4-hydrogen-medium' "$calls/orca-ide.log"
  allow "fix 提示詞含 lock.sh shared、source .scratch/env.sh 與不自行開單" bash -c \
    "test -f '$wt/.scratch/prompt-fix1.txt' && grep -qE 'lock\\.sh[[:space:]]+shared' '$wt/.scratch/prompt-fix1.txt' && grep -q 'source .scratch/env.sh' '$wt/.scratch/prompt-fix1.txt' && grep -q '不自行開單' '$wt/.scratch/prompt-fix1.txt'"

  rm -f "$calls/orca-ide.log"
  echo "stale" >"$wt/.scratch/merge.md"
  allow "dispatch.sh merge（寫入 env.sh、時鐘檢查與排隊鎖）" "$tdir/dispatch.sh" merge 212 212-ticket-scripts --close term-launch
  allow "merge 派工前清除舊 merge.md" test ! -e "$wt/.scratch/merge.md"
  allow "merge 先關閉舊 terminal" grep -q '^terminal close --terminal term-launch' "$calls/orca-ide.log"
  allow "merge 寫入隔離設定 .scratch/env.sh" grep -q 'E2E_COMPOSE_PROJECT=auth-e2e-212' "$wt/.scratch/env.sh"
  allow "merge 提示詞包含 clock-check.sh start 與 check" bash -c \
    "grep -q 'clock-check\\.sh start' '$wt/.scratch/prompt-merge.txt' && grep -q 'clock-check\\.sh check' '$wt/.scratch/prompt-merge.txt'"
  allow "merge 提示詞含 docker compose 啟動與清除的 lock.sh shared" bash -c \
    "grep -qE 'lock\\.sh[[:space:]]+shared.*docker compose.*up -d --build --wait' '$wt/.scratch/prompt-merge.txt' && grep -qE 'lock\\.sh[[:space:]]+shared.*docker compose.*down -v --rmi local' '$wt/.scratch/prompt-merge.txt'"
  allow "merge 提示詞含 lock.sh exclusive" grep -qE 'lock\.sh[[:space:]]+exclusive' "$wt/.scratch/prompt-merge.txt"
  allow "merge 提示詞要求每次呼叫重載 .scratch/env.sh" grep -q 'source \.scratch/env\.sh' "$wt/.scratch/prompt-merge.txt"
  allow "merge 提示詞要求後端測試結束後才跑瀏覽器測試且不可少跑或調設定" bash -c \
    "grep -qE '後端測試.*結束.*test:e2e|test:e2e.*後端測試' '$wt/.scratch/prompt-merge.txt' && grep -q '後端測試失敗仍要跑完前端' '$wt/.scratch/prompt-merge.txt' && grep -q '不可調整 workers' '$wt/.scratch/prompt-merge.txt'"
  allow "merge 提示詞要求失敗時保存證據、重跑整組與 trace 判讀規則" bash -c \
    "grep -qE 'test-results.*重跑|保存證據' '$wt/.scratch/prompt-merge.txt' && ! grep -q '重跑失敗案例' '$wt/.scratch/prompt-merge.txt' && grep -q '重跑失敗的那一整組' '$wt/.scratch/prompt-merge.txt' && grep -q '整組通過' '$wt/.scratch/prompt-merge.txt' && grep -q '兩次結果' '$wt/.scratch/prompt-merge.txt' && grep -q '六組數字填重跑後' '$wt/.scratch/prompt-merge.txt' && grep -q '_failureText' '$wt/.scratch/prompt-merge.txt' && grep -q 'net::ERR_NETWORK_CHANGED' '$wt/.scratch/prompt-merge.txt' && grep -q '不可寫成不穩定' '$wt/.scratch/prompt-merge.txt'"
  allow "merge 提示詞要求不可停止或刪除其他容器" grep -qE '不可停止|其他.*容器' "$wt/.scratch/prompt-merge.txt"
  allow "merge 提示詞含六組固定格式範例" bash -c \
    "grep -q 'IdentityApi.Tests: <N> 通過, 0 失敗, <N> 略過' '$wt/.scratch/prompt-merge.txt' && grep -q 'DemoHub.Tests: <N> 通過, 0 失敗, <N> 略過' '$wt/.scratch/prompt-merge.txt'"

  # 3. sync.sh（含產生檔衝突自動解決 + 一般衝突中止）
  echo "main change" >"$repo/main-only.txt"
  echo "<html>main-generated</html>" >"$repo/docs/auth-platform-spec-guide.html"
  echo "<svg>main-svg</svg>" >"$repo/docs/diagrams/01-system-topology.svg"
  git -C "$repo" add main-only.txt docs && git -C "$repo" commit -q -m "main 前進"

  echo "<html>wt-generated</html>" >"$wt/docs/auth-platform-spec-guide.html"
  echo "<svg>wt-svg</svg>" >"$wt/docs/diagrams/01-system-topology.svg"
  echo "feat" >"$wt/feat.txt"
  git -C "$wt" add -A && git -C "$wt" commit -q -m "feat: 實作" -m "Bundle: #212"

  allow "sync.sh 併入 main 並自動處理產出物衝突（含 SVG）" "$tdir/sync.sh" 212 212-ticket-scripts
  allow "sync.sh 後 main 為 HEAD 祖先" git -C "$wt" merge-base --is-ancestor main HEAD
  allow "sync.sh 重建產出物並納入提交" bash -c \
    "grep -qx '<html>rebuilt</html>' '$wt/docs/auth-platform-spec-guide.html' && grep -qx '<svg>rebuilt</svg>' '$wt/docs/diagrams/01-system-topology.svg'"
  local out rc
  out=$(git -C "$wt" status --porcelain 2>&1); rc=$?
  report "$((rc != 0 || ${#out} != 0))" "sync.sh 後工作目錄乾淨" "rc=$rc $out"

  # 3b. sync.sh 遇到一般檔案衝突（含同時有產出物衝突）應保留合併中狀態並提示處置指令，不可自動 commit
  echo "main-conflict" >"$repo/conflict.txt"
  echo "<html>main-gen-2</html>" >"$repo/docs/auth-platform-spec-guide.html"
  git -C "$repo" add conflict.txt docs && git -C "$repo" commit -q -m "main conflict"
  echo "wt-conflict" >"$wt/conflict.txt"
  echo "<html>wt-gen-2</html>" >"$wt/docs/auth-platform-spec-guide.html"
  git -C "$wt" add -A && git -C "$wt" commit -q -m "wt conflict" -m "Bundle: #212"
  local wt_before_conflict
  wt_before_conflict=$(git -C "$wt" rev-parse HEAD)
  block "sync.sh 同時有產出物與一般檔衝突時中止且提示處置指令" '合併已暫停|merge --abort' "$tdir/sync.sh" 212 212-ticket-scripts
  allow "sync.sh 衝突後保留 MERGE_HEAD（合併中狀態）" test -f "$(git -C "$wt" rev-parse --git-path MERGE_HEAD)"
  allow "sync.sh 衝突中止後未自動 commit" test "$(git -C "$wt" rev-parse HEAD)" = "$wt_before_conflict"
  git -C "$wt" merge --abort >/dev/null 2>&1 || true
  git -C "$wt" reset -q --hard HEAD~1
  git -C "$repo" reset -q --hard HEAD~1
  "$tdir/sync.sh" 212 212-ticket-scripts >/dev/null 2>&1 || true

  # 3c. main 未前進時 sync.sh 不執行 docs:build
  local old_pkg
  old_pkg=$(cat "$wt/package.json")
  printf '{"name":"verify","private":true,"scripts":{"docs:build":"exit 1"}}\n' >"$wt/package.json"
  git -C "$wt" add package.json && git -C "$wt" commit -q -m "test: docs:build fail" -m "Bundle: #212"
  allow "sync.sh main 未前進時不執行 docs:build" "$tdir/sync.sh" 212 212-ticket-scripts
  printf '%s\n' "$old_pkg" >"$wt/package.json"
  git -C "$wt" add package.json && git -C "$wt" commit -q -m "test: restore package.json" -m "Bundle: #212"

  # 4. finish.sh 正常併回、清除、關單（從 prompt-merge.txt 擷取格式範例；並測 R6 fallback 刪分支）
  local wt_head
  wt_head=$(git -C "$wt" rev-parse HEAD)
  awk '/^結論：通過/{p=1} p{print} /^npm run test:e2e:/{exit}' "$wt/.scratch/prompt-merge.txt" \
    | sed "s/<HEAD SHA>/$wt_head/g; s/<N>/5/g" >"$wt/.scratch/merge.md"
  echo "untracked note" >"$repo/untracked-ok.txt"

  allow "finish.sh 正常併回、清除、關單（含 R6 fallback 刪分支）" env FAKE_ORCA_RM_KEEP_BRANCH=1 "$tdir/finish.sh" 212 212-ticket-scripts
  allow "finish.sh 備份報告至 .scratch/reports/212" test -f "$repo/.scratch/reports/212/merge.md"
  allow "finish.sh 將 worktree commit 併入 main" git -C "$repo" merge-base --is-ancestor "$wt_head" main
  allow "finish.sh 呼叫 docker compose down" grep -q 'compose -p auth-e2e-212 .*down -v --rmi local' "$calls/docker.log"
  allow "finish.sh 移除 worktree" test ! -e "$wt"
  allow "finish.sh fallback 刪除本地分支（R6）" bash -c "! git -C '$repo' show-ref --verify --quiet refs/heads/yaochangyu/212-ticket-scripts"
  allow "finish.sh 關閉 GitHub issue" grep -q '^issue close 212' "$calls/gh.log"
  allow "絕不執行 git push" test ! -e "$calls/git-push.log"
}

seg_finish_guards() {
  echo "== finish.sh 安全門檻（任一失敗皆中止且不動 main / worktree / 分支 / 容器 / 工單）"
  setup_sandbox "$SEG"
  local repo=$SEG/repo
  local calls=$SEG/calls
  export PATH="$SEG/bin:$PATH"
  export ORCA_CLI_COMMAND="$SEG/bin/orca-ide"
  export FAKE_CALLS_DIR="$calls"
  export FAKE_REPO_ROOT="$repo"
  local tdir="$repo/scripts/tickets"

  local wt="$repo/212-guard"
  git -C "$repo" worktree add -q "$wt" -b "yaochangyu/212-guard" main
  echo "work" >"$wt/work.txt"
  git -C "$wt" add work.txt
  git -C "$wt" commit -q -m "feat: work" -m "Bundle: #212"

  local wt_head main_head
  wt_head=$(git -C "$wt" rev-parse HEAD)
  main_head=$(git -C "$repo" rev-parse main)

  write_ok_report() {
    cat >"$wt/.scratch/merge.md" <<EOF
結論：通過
Commit: $1
IdentityApi.Tests: 10 通過, 0 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
DemoHub.Tests: 7 通過, 0 失敗, 0 略過
E2E.Tests: 3 通過, 0 失敗, 0 略過
npm run test:e2e: 8 通過, 0 失敗, 0 略過
EOF
  }
  mkdir -p "$wt/.scratch"

  assert_untouched() {
    local label=$1
    local expected_main=${2:-$main_head}
    allow "$label：main 未動" test "$(git -C "$repo" rev-parse main)" = "$expected_main"
    allow "$label：worktree 未動" test -d "$wt" -a "$(git -C "$wt" rev-parse HEAD)" = "$wt_head"
    allow "$label：分支未動" test "$(git -C "$repo" rev-parse --verify refs/heads/yaochangyu/212-guard 2>/dev/null || echo MISSING)" = "$wt_head"
    allow "$label：未動容器" test ! -e "$calls/docker.log"
    allow "$label：未呼叫 orca-ide" test ! -e "$calls/orca-ide.log"
    allow "$label：未關單" test ! -e "$calls/gh.log"
    allow "$label：未 push" test ! -e "$calls/git-push.log"
  }

  # 1. 沒有完整測試報告
  rm -f "$wt/.scratch/merge.md"
  block "缺 merge.md 中止" '缺少.*merge\.md|找不到.*merge\.md|merge\.md.*不存在' "$tdir/finish.sh" 212 212-guard
  assert_untouched "缺報告"

  # 2. 報告不是全部通過
  cat >"$wt/.scratch/merge.md" <<EOF
結論：失敗
Commit: $wt_head
IdentityApi.Tests: 10 通過, 1 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
DemoHub.Tests: 7 通過, 0 失敗, 0 略過
E2E.Tests: 3 通過, 0 失敗, 0 略過
npm run test:e2e: 8 通過, 0 失敗, 0 略過
EOF
  block "報告未通過中止" '結論.*(未通過|非通過|失敗)|報告未通過' "$tdir/finish.sh" 212 212-guard
  assert_untouched "報告失敗"

  # 2a. 結論部分比對繞過（結論：通過率不足、內文引用「結論：通過」、超過前 10 行）
  sed '1s/.*/結論：通過率不足（失敗）/' <<<"$(write_ok_report "$wt_head"; cat "$wt/.scratch/merge.md")" >"$wt/.scratch/merge.md"
  block "報告「結論：通過率不足」不可誤放行" '報告未通過|結論' "$tdir/finish.sh" 212 212-guard
  assert_untouched "結論部分比對"

  cat >"$wt/.scratch/merge.md" <<EOF
結論：失敗
Commit: $wt_head
IdentityApi.Tests: 10 通過, 0 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
DemoHub.Tests: 7 通過, 0 失敗, 0 略過
E2E.Tests: 3 通過, 0 失敗, 0 略過
npm run test:e2e: 8 通過, 0 失敗, 0 略過
未達標，不可寫「結論：通過」
EOF
  block "報告「結論：失敗」但內文引用「結論：通過」不可誤放行" '報告未通過|結論' "$tdir/finish.sh" 212 212-guard
  assert_untouched "內文引用結論"

  {
    for _ in $(seq 10); do echo "第 N 行前言"; done
    echo "結論：通過"
    echo "Commit: $wt_head"
    echo "IdentityApi.Tests: 10 通過, 0 失敗, 0 略過"
    echo "DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過"
    echo "AdminApi.Tests: 4 通過, 0 失敗, 0 略過"
    echo "DemoHub.Tests: 7 通過, 0 失敗, 0 略過"
    echo "E2E.Tests: 3 通過, 0 失敗, 0 略過"
    echo "npm run test:e2e: 8 通過, 0 失敗, 0 略過"
  } >"$wt/.scratch/merge.md"
  block "結論寫在第 10 行之後不可誤放行" '報告未通過|結論' "$tdir/finish.sh" 212 212-guard
  assert_untouched "超過10行"

  # 2b. 寫了結論通過但缺其中一組測試
  cat >"$wt/.scratch/merge.md" <<EOF
結論：通過
Commit: $wt_head
IdentityApi.Tests: 10 通過, 0 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
DemoHub.Tests: 7 通過, 0 失敗, 0 略過
E2E.Tests: 3 通過, 0 失敗, 0 略過
EOF
  block "報告缺測試組別中止" 'npm run test:e2e|缺.*測試|六組' "$tdir/finish.sh" 212 212-guard
  assert_untouched "缺組別"

  # 2c. 寫了結論通過且六組都在，但其中一組失敗數非 0
  cat >"$wt/.scratch/merge.md" <<EOF
結論：通過
Commit: $wt_head
IdentityApi.Tests: 10 通過, 0 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
DemoHub.Tests: 7 通過, 0 失敗, 0 略過
E2E.Tests: 2 通過, 1 失敗, 0 略過
npm run test:e2e: 8 通過, 0 失敗, 0 略過
EOF
  block "報告有組別失敗數非 0 中止" 'E2E\.Tests|失敗數|非 0' "$tdir/finish.sh" 212 212-guard
  assert_untouched "單組失敗"

  # 3. 報告對應 commit 不是目前 HEAD
  write_ok_report "0000000000000000000000000000000000000000"
  block "報告 commit 不符 HEAD 中止" 'Commit.*(不符|不一致)|HEAD.*(不符|不一致)' "$tdir/finish.sh" 212 212-guard
  assert_untouched "commit不符"

  # 4. worktree 工作目錄不乾淨
  write_ok_report "$wt_head"
  echo "dirty" >"$wt/dirty.txt"
  block "worktree 不乾淨中止" 'worktree.*(不乾淨|未提交|dirty)' "$tdir/finish.sh" 212 212-guard
  rm -f "$wt/dirty.txt"
  assert_untouched "wt不乾淨"

  # 4b. 主目錄已追蹤檔不乾淨
  echo "# dirty" >>"$repo/docker-compose.yml"
  block "主目錄已追蹤檔不乾淨中止" '(主目錄|主 repo|main).*?(不乾淨|未提交|dirty)' "$tdir/finish.sh" 212 212-guard
  git -C "$repo" checkout -- docker-compose.yml
  assert_untouched "主目錄不乾淨"

  # 4c. 主目錄未追蹤檔會被 merge 覆蓋
  echo "would-be-overwritten" >"$repo/work.txt"
  block "主目錄未追蹤檔會被覆蓋時中止" 'untracked|would be overwritten|merge|覆蓋' "$tdir/finish.sh" 212 212-guard
  rm -f "$repo/work.txt"
  assert_untouched "未追蹤檔覆蓋"

  # 5. 目前不在 main
  git -C "$repo" checkout -q -b other-branch
  block "主目錄不在 main 中止" '(不在|非).*main|branch.*main' "$tdir/finish.sh" 212 212-guard
  git -C "$repo" checkout -q main
  assert_untouched "不在main"

  # 6. main 已前進（尚未併回時中止）
  git -C "$repo" commit -q --allow-empty -m "main 前進"
  local advanced_main
  advanced_main=$(git -C "$repo" rev-parse main)
  block "main 已前進中止" 'main.*(已前進|非.*祖先)|not.*ancestor|ff-only' "$tdir/finish.sh" 212 212-guard
  assert_untouched "main前進" "$advanced_main"

  # 7. 備份失敗時中止且不可刪 worktree（在 merge 前或備份失敗時）
  git -C "$repo" reset -q --hard "$main_head"
  write_ok_report "$wt_head"
  mkdir -p "$repo/.scratch/reports/212"
  chmod 555 "$repo/.scratch/reports/212"
  block "備份失敗時中止且不刪 worktree" '備份|cp|Permission denied|失敗' "$tdir/finish.sh" 212 212-guard
  allow "備份失敗後 worktree 仍存在" test -d "$wt"
  chmod 755 "$repo/.scratch/reports/212"
  rm -rf "$repo/.scratch/reports/212"

  # 8. 已併入 main 後，即使他單推進 main，重跑 finish.sh 仍可續跑清除與關單
  git -C "$repo" merge --ff-only "yaochangyu/212-guard" >/dev/null 2>&1
  git -C "$repo" commit -q --allow-empty -m "他單推進 main"
  allow "已併回後 main 再前進時重跑 finish.sh 可續跑完成" "$tdir/finish.sh" 212 212-guard
  allow "續跑後 worktree 已移除" test ! -e "$wt"
  allow "續跑後已關單" grep -q '^issue close 212' "$calls/gh.log"
}

seg_env() {
  echo "== 隔離設定（公式一致、範圍有效、不撞主環境與彼此）"
  local env_sh="$TICKETS_DIR/env.sh"
  if [ ! -f "$env_sh" ]; then
    report 1 "env.sh 存在" "找不到 $env_sh"
    return
  fi

  check_ticket_env() {
    local n=$1
    local expected_s=$((n % 128 + 128))
    local vars
    vars=$(
      set -e
      eval "$(bash "$env_sh" "$n")"
      printf '%s\n' "$E2E_COMPOSE_PROJECT" "$AUTH_NET_PREFIX" \
        "$E2E_MEMBER_PORT" "$E2E_AUTH_PORT" "$E2E_DEVELOPER_PORT" \
        "$E2E_ADMIN_PORT" "$E2E_MAILPIT_PORT" "$E2E_SMSPIT_PORT" \
        "$LDAP_TEST_NET_PREFIX_1" "$LDAP_TEST_NET_PREFIX_2" "$LDAP_TEST_PORT_BASE"
    ) || { report 1 "env.sh #$n 可執行" "eval 失敗"; return; }

    mapfile -t v <<<"$vars"
    allow "env #$n compose 專案名稱" test "${v[0]}" = "auth-e2e-$n"
    allow "env #$n AUTH_NET_PREFIX 與現行公式一致" test "${v[1]}" = "10.201.$expected_s"
    allow "env #$n LDAP_TEST_NET_PREFIX_1" test "${v[8]}" = "10.202.$expected_s"
    allow "env #$n LDAP_TEST_NET_PREFIX_2" test "${v[9]}" = "10.203.$expected_s"
    allow "env #$n LDAP_TEST_PORT_BASE" test "${v[10]}" = "${expected_s}10"

    local p seen=" "
    for idx in 2 3 4 5 6 7; do
      p=${v[$idx]}
      if ! [[ "$p" =~ ^[0-9]+$ ]] || [ "$p" -lt 1024 ] || [ "$p" -gt 65535 ]; then
        report 1 "env #$n 埠號範圍有效 ($p)" "超出範圍"
        return
      fi
      case "$p" in
        8080|8091|8092|8093|8025|8026)
          report 1 "env #$n 不撞主環境埠 ($p)" "撞到主環境預設埠"
          return ;;
      esac
      if [[ "$seen" == *" $p "* ]]; then
        report 1 "env #$n 埠號不重複 ($p)" "埠號重複"
        return
      fi
      seen+="$p "
    done
    report 0 "env #$n 六個埠號有效、不重複且不撞主環境" ""
  }

  check_ticket_env 1
  check_ticket_env 125
  check_ticket_env 212
  check_ticket_env 999

  # 不同單號（非同餘 mod 128）埠與網段不重疊
  local a b
  a=$(bash "$env_sh" 212)
  b=$(bash "$env_sh" 213)
  allow "不同單號 (#212 vs #213) 輸出不同隔離設定" test "$a" != "$b"
}

seg_lock() {
  echo "== 排隊鎖（雙模式、行程群組鎖、只殺包裝不釋放、逾時訊息）"
  local lock_sh="$TICKETS_DIR/lock.sh"
  if [ ! -f "$lock_sh" ]; then
    report 1 "lock.sh 存在" "找不到 $lock_sh"
    return
  fi

  export TICKET_LOCK_FILE="$SEG/test.lock"
  local seq_log="$SEG/seq.log"

  # 1a. 兩個 shared 可同時並行
  rm -f "$SEG/s1" "$SEG/s2"
  bash "$lock_sh" shared -- bash -c "touch '$SEG/s1'; for i in \$(seq 60); do [ -f '$SEG/s2' ] && exit 0; sleep 0.05; done; exit 1" &
  local sp1=$!
  bash "$lock_sh" shared -- bash -c "touch '$SEG/s2'; for i in \$(seq 60); do [ -f '$SEG/s1' ] && exit 0; sleep 0.05; done; exit 1" &
  local sp2=$!
  local sr1=0 sr2=0
  wait "$sp1" || sr1=$?
  wait "$sp2" || sr2=$?
  report "$((sr1 != 0 || sr2 != 0))" "排隊鎖：兩個 shared 可同時並行" "sr1=$sr1 sr2=$sr2"

  # 1b. exclusive 擋 shared
  : >"$seq_log"; rm -f "$SEG/ex1.ready"
  bash "$lock_sh" exclusive -- bash -c "echo ex_start >>'$seq_log'; touch '$SEG/ex1.ready'; sleep 0.3; echo ex_end >>'$seq_log'" &
  local p1=$!
  wait_for_file "$SEG/ex1.ready"
  bash "$lock_sh" shared -- bash -c "echo sh_after >>'$seq_log'" &
  local p2=$!
  wait "$p1" "$p2"
  allow "排隊鎖：exclusive 持有時 shared 須等待" test "$(tr '\n' ',' <"$seq_log")" = "ex_start,ex_end,sh_after,"

  # 1c. shared 擋 exclusive
  : >"$seq_log"; rm -f "$SEG/sh1.ready"
  bash "$lock_sh" shared -- bash -c "echo sh_start >>'$seq_log'; touch '$SEG/sh1.ready'; sleep 0.3; echo sh_end >>'$seq_log'" &
  local p3=$!
  wait_for_file "$SEG/sh1.ready"
  bash "$lock_sh" exclusive -- bash -c "echo ex_after >>'$seq_log'" &
  local p4=$!
  wait "$p3" "$p4"
  allow "排隊鎖：shared 持有時 exclusive 須等待" test "$(tr '\n' ',' <"$seq_log")" = "sh_start,sh_end,ex_after,"

  # 1d. 兩個 exclusive 互斥
  : >"$seq_log"; rm -f "$SEG/ex2.ready"
  bash "$lock_sh" exclusive -- bash -c "echo e1_start >>'$seq_log'; touch '$SEG/ex2.ready'; sleep 0.3; echo e1_end >>'$seq_log'" &
  local p5=$!
  wait_for_file "$SEG/ex2.ready"
  bash "$lock_sh" exclusive -- bash -c "echo e2_after >>'$seq_log'" &
  local p6=$!
  wait "$p5" "$p6"
  allow "排隊鎖：兩個 exclusive 互斥" test "$(tr '\n' ',' <"$seq_log")" = "e1_start,e1_end,e2_after,"

  # 1e. 預設逾時為 3600 秒（60 分鐘）
  allow "排隊鎖：預設逾時為 3600 秒" grep -qE 'TICKET_LOCK_TIMEOUT:-3600' "$lock_sh"

  # 2. 持有者失敗後自動釋放
  bash "$lock_sh" exclusive -- bash -c "exit 42" >/dev/null 2>&1 || true
  allow "排隊鎖：持有者失敗後立即釋放" env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" shared -- true

  # 3a. 只殺包裝腳本（kill -9），被執行指令仍在跑時鎖不可釋放
  rm -f "$SEG/child.ready" "$SEG/child.pid"
  setsid bash "$lock_sh" exclusive -- bash -c "echo \$\$ >'$SEG/child.pid'; touch '$SEG/child.ready'; exec sleep 30" </dev/null >/dev/null 2>&1 &
  local pgid=$!
  wait_for_file "$SEG/child.ready"
  local child_pid
  child_pid=$(cat "$SEG/child.pid")
  kill -9 "$pgid" 2>/dev/null || true
  wait "$pgid" 2>/dev/null || true
  allow "排隊鎖：只殺包裝後子指令仍在跑" kill -0 "$child_pid"
  block "排隊鎖：只殺包裝但指令仍在跑時鎖不可釋放" '逾時|timeout' \
    env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" exclusive -- true

  # 3b. 殺掉整個行程群組後，鎖自動釋放
  kill -9 -- -"$pgid" 2>/dev/null || true
  kill -9 "$child_pid" 2>/dev/null || true
  sleep 0.1
  allow "排隊鎖：整個行程群組結束後自動釋放" \
    env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" exclusive -- true

  # 4. 等待逾時有明確訊息
  rm -f "$SEG/hold.ready"
  setsid bash "$lock_sh" exclusive -- bash -c "touch '$SEG/hold.ready'; exec sleep 10" </dev/null >/dev/null 2>&1 &
  local hold_pgid=$!
  wait_for_file "$SEG/hold.ready"
  block "排隊鎖：逾時中止並輸出明確訊息" '逾時|timeout' \
    env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" shared -- true
  kill -9 -- -"$hold_pgid" 2>/dev/null || true
  wait "$hold_pgid" 2>/dev/null || true

  # 5. 匯出關閉常駐編譯行程的環境變數
  allow "排隊鎖：匯出關閉常駐編譯行程環境變數" bash -c \
    "out=\$(bash '$lock_sh' shared -- env); grep -q '^MSBUILDDISABLENODEREUSE=1$' <<<\"\$out\" && grep -q '^DOTNET_CLI_USE_MSBUILD_SERVER=0$' <<<\"\$out\" && grep -q '^UseSharedCompilation=false$' <<<\"\$out\""

  # 6. 未設 TICKET_LOCK_FILE 時，從主目錄、子目錄、worktree 取得同一絕對路徑鎖檔
  local lrepo="$SEG/lock-repo"
  git init -q -b main "$lrepo"
  mkdir -p "$lrepo/scripts/tickets" "$lrepo/sub/dir"
  cp "$lock_sh" "$lrepo/scripts/tickets/lock.sh"
  git -C "$lrepo" add -A && git -C "$lrepo" commit -q -m "init"
  git -C "$lrepo" worktree add -q "$lrepo/wt1" -b wt1 main
  local p_main p_sub p_wt
  p_main=$(unset TICKET_LOCK_FILE; cd "$lrepo" && bash scripts/tickets/lock.sh shared -- bash -c 'readlink /proc/$$/fd/9')
  p_sub=$(unset TICKET_LOCK_FILE; cd "$lrepo/sub/dir" && bash ../../scripts/tickets/lock.sh shared -- bash -c 'readlink /proc/$$/fd/9')
  p_wt=$(unset TICKET_LOCK_FILE; cd "$lrepo/wt1" && bash ../scripts/tickets/lock.sh shared -- bash -c 'readlink /proc/$$/fd/9')
  allow "排隊鎖：預設鎖檔為一致的絕對路徑且不建假 .git" bash -c \
    "[[ '$p_main' = /* ]] && [ '$p_main' = '$p_sub' ] && [ '$p_main' = '$p_wt' ] && [ ! -e '$lrepo/sub/dir/.git' ]"
}

seg_clock() {
  echo "== 主機時鐘檢查（開始記錄、結束比對牆鐘 vs uptime，差 > 2s 標明但不中止）"
  local clock_sh="$TICKETS_DIR/clock-check.sh"
  if [ ! -f "$clock_sh" ]; then
    report 1 "clock-check.sh 存在" "找不到 $clock_sh"
    return
  fi

  run_clock_case() {
    local label=$1 w1=$2 u1=$3 w2=$4 u2=$5 expect_warn=$6
    local st="$SEG/clock-$label.state"
    local out rc
    TICKET_WALL_CMD="echo $w1" TICKET_UPTIME_CMD="echo $u1" bash "$clock_sh" start "$st" >/dev/null 2>&1 || {
      report 1 "$label：start 成功" "start 失敗"; return
    }
    out=$(TICKET_WALL_CMD="echo $w2" TICKET_UPTIME_CMD="echo $u2" bash "$clock_sh" check "$st" 2>&1); rc=$?
    if [ "$rc" != 0 ]; then
      report 1 "$label：不中止（exit 0）" "rc=$rc $out"; return
    fi
    if [ "$expect_warn" = 1 ]; then
      grep -qE '時鐘|偏移|往回|drift|WARNING' <<<"$out"
      report "$?" "$label：差距 > 2s 明確標明" "$out"
    else
      if grep -qE '時鐘|偏移|往回|drift|WARNING' <<<"$out"; then
        report 1 "$label：2s 內不誤報警告" "$out"
      else
        report 0 "$label：2s 內不誤報警告" ""
      fi
    fi
  }

  run_clock_case "正常前進"     1700000000 1000.00 1700000010 1010.00 0
  run_clock_case "邊界內(2秒)"  1700000000 1000.00 1700000012 1010.00 0
  run_clock_case "牆鐘往回跳"   1700000000 1000.00 1699999995 1010.00 1
  run_clock_case "牆鐘往前大跳" 1700000000 1000.00 1700000020 1010.00 1
}

seg_hygiene() {
  echo "== 靜態檢查（語法、</dev/null、check.sh 涵蓋與無個人路徑／email／憑證）"
  local sh_files=()
  if [ -d "$TICKETS_DIR" ]; then
    shopt -s nullglob
    sh_files=("$TICKETS_DIR"/*.sh)
    shopt -u nullglob
  fi
  if [ "${#sh_files[@]}" -eq 0 ]; then
    report 1 "scripts/tickets/*.sh 存在且通過 bash -n" "目錄或腳本不存在：$TICKETS_DIR"
    return
  fi

  local f
  for f in "${sh_files[@]}"; do
    allow "bash -n $(basename "$f")" bash -n "$f"
  done

  # 檢查呼叫 orca-ide / ORCA_CLI_COMMAND 的行皆含 </dev/null
  local missing_devnull=""
  for f in "${sh_files[@]}"; do
    local bad_lines
    bad_lines=$(grep -nE '(\$ORCA|\$\{ORCA_CLI_COMMAND|orca-ide )' "$f" | grep -vE '^[0-9]+:[[:space:]]*#' | grep -v 'ORCA_CLI_COMMAND:-' | grep -v '</dev/null' || true)
    [ -z "$bad_lines" ] || missing_devnull+="$f: $bad_lines"$'\n'
  done
  allow "呼叫 orca-ide 的指令皆含 </dev/null" test -z "$missing_devnull"

  # 檢查 scripts/check.sh 確實能抓到 scripts/tickets/*.sh 的語法錯誤
  local chk_dir="$SEG/check-test"
  mkdir -p "$chk_dir/scripts/tickets" "$chk_dir/.githooks" "$chk_dir/docs/diagrams" "$chk_dir/docs/specs"
  cp "$ROOT/scripts/check.sh" "$chk_dir/scripts/check.sh"
  cp "$ROOT/tsconfig.e2e.json" "$chk_dir/tsconfig.e2e.json" 2>/dev/null || printf '{}\n' >"$chk_dir/tsconfig.e2e.json"
  mkdir -p "$chk_dir/e2e"
  ln -s "$ROOT/node_modules" "$chk_dir/node_modules"
  printf '{"name":"chk","private":true,"scripts":{"docs:build":"true"}}\n' >"$chk_dir/package.json"
  printf 'if true; then\n' >"$chk_dir/scripts/tickets/broken.sh"
  block "scripts/check.sh 實跑可抓到 scripts/tickets/*.sh 語法錯誤" '語法錯誤：scripts/tickets/broken\.sh' \
    bash "$chk_dir/scripts/check.sh"

  local targets=("${sh_files[@]}" "$ROOT/docs/agents/orca-ticket-flow.md")
  for f in "${targets[@]}"; do
    [ -f "$f" ] || { report 1 "目標檔案存在：$f" "找不到 $f"; return; }
  done
  local flow_doc="$ROOT/docs/agents/orca-ticket-flow.md"
  allow "orca-ticket-flow.md 含完整順序、blocked_by、格式範例、撞埠診斷、衝突處置與關單指令" bash -c \
    "grep -q 'blocked_by' '$flow_doc' && grep -qE 'create\.sh.*review-test.*dev.*review-code.*fix.*sync\.sh.*merge.*finish\.sh' '$flow_doc' && grep -q 'IdentityApi.Tests: <N> 通過, 0 失敗, <N> 略過' '$flow_doc' && grep -q 'DemoHub.Tests: <N> 通過, 0 失敗, <N> 略過' '$flow_doc' && grep -q 'ss -ltnH' '$flow_doc' && grep -q 'merge --abort' '$flow_doc' && grep -q 'gh issue close' '$flow_doc'"
  local forbidden='(/home/|/tmp/claude-|C:\\Users\\|wsl\.localhost|ghp_[A-Za-z0-9]+|glpat-[A-Za-z0-9]+|BEGIN [A-Z ]*PRIVATE KEY|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})'
  local hits rc
  hits=$(grep -nE "$forbidden" "${targets[@]}" 2>&1); rc=$?
  if [ "$rc" = 1 ]; then
    report 0 "腳本與文件不含個人路徑、Windows 路徑、email、憑證" ""
  else
    report 1 "腳本與文件不含個人路徑、Windows 路徑、email、憑證" "rc=$rc $hits"
  fi
}

segments=(seg_lifecycle seg_finish_guards seg_env seg_lock seg_clock seg_hygiene)
pids=()
for name in "${segments[@]}"; do
  (
    FAILED=0
    PASSED=0
    SEG=$TMP/$name
    mkdir -p "$SEG"
    "$name"
    [ "$FAILED" = 0 ]
  ) >"$TMP/$name.log" 2>&1 &
  pids+=($!)
done

status=0
for i in "${!segments[@]}"; do
  wait "${pids[$i]}" || status=1
  cat "$TMP/${segments[$i]}.log"
done

echo
echo "通過 $(cat "$TMP"/*.log | grep -c '^PASS ')，失敗 $(cat "$TMP"/*.log | grep -c '^FAIL ')"
exit "$status"
