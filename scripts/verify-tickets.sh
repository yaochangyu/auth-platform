#!/usr/bin/env bash
# 驗證 scripts/tickets/ 工單流程腳本（#212）。
# 全部在暫存 git repo 內以假的 orca-ide、gh、docker 執行，不碰真實的 Orca、GitHub、Docker 與主環境。
# 用法：bash scripts/verify-tickets.sh
set -uo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE ORCA_CLI_COMMAND PLAYWRIGHT_LIST_CMD E2E_COMPOSE_PROJECT
export GIT_AUTHOR_NAME=verify GIT_AUTHOR_EMAIL=verify@example.invalid
export GIT_COMMITTER_NAME=verify GIT_COMMITTER_EMAIL=verify@example.invalid

TICKETS_DIR=$ROOT/scripts/tickets
# pyenv 之類的 shim 每次啟動多花約 0.1 秒，本腳本呼叫上百次：解析一次真正的直譯器
PATH=$(dirname "$(python3 -c 'import sys; print(sys.executable)')"):$PATH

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

has_all() { # <檔案> <ERE...>：全部樣式都要出現
  local f=$1 p; shift
  for p in "$@"; do grep -qE -e "$p" "$f" || { echo "$f 缺少 $p"; return 1; }; done
}

prompt_requires_check() { # <提示詞檔> <dev|merge>
  has_all "$1" 'check-scenarios\.sh main' '名稱與結果' '執行數' '--logger trx' \
    '--results-directory \.scratch/trx' 'rm -rf \.scratch/trx' '(不可|禁止)[^。]*--no-build' || return 1
  if [ "$2" = dev ]; then
    has_all "$1" '先 commit 再跑測試'
  else
    has_all "$1" '\.scratch/trx-1' 'test-results/results\.json' || return 1
    local e2e check
    e2e=$(grep -nE -e '-- npm run test:e2e' "$1" | head -n 1 | cut -d: -f1)
    check=$(grep -nE 'check-scenarios\.sh main' "$1" | head -n 1 | cut -d: -f1)
    [ -n "$e2e" ] && [ "$check" -gt "$e2e" ] || { echo "核對指令須排在 npm run test:e2e 之後"; return 1; }
  fi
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
  printf '.scratch/\ntest-results/\n' >"$repo/.gitignore"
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
  allow "dev 提示詞要求以 trx 核對情境有執行（#215）" prompt_requires_check "$wt/.scratch/prompt-dev.txt" dev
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
  allow "fix 提示詞要求以 trx 核對情境有執行（#215）" prompt_requires_check "$wt/.scratch/prompt-fix1.txt" dev
  allow "fix 提示詞含 lock.sh shared、source .scratch/env.sh 與不自行開單" bash -c \
    "test -f '$wt/.scratch/prompt-fix1.txt' && grep -qE 'lock\\.sh[[:space:]]+shared' '$wt/.scratch/prompt-fix1.txt' && grep -q 'source .scratch/env.sh' '$wt/.scratch/prompt-fix1.txt' && grep -q '不自行開單' '$wt/.scratch/prompt-fix1.txt'"

  rm -f "$calls/orca-ide.log"
  echo "stale" >"$wt/.scratch/merge.md"
  allow "dispatch.sh merge（寫入 env.sh、時鐘檢查與排隊鎖）" "$tdir/dispatch.sh" merge 212 212-ticket-scripts --close term-launch
  allow "merge 派工前清除舊 merge.md" test ! -e "$wt/.scratch/merge.md"
  allow "merge 提示詞要求以 trx 核對情境有執行（#215）" prompt_requires_check "$wt/.scratch/prompt-merge.txt" merge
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

  make_results trx "$wt/.scratch/trx/before-sync.trx" 0 "$wt" 'N.甲Feature|甲|Passed'
  allow "sync.sh 併入 main 並自動處理產出物衝突（含 SVG）" \
    env GIT_COMMITTER_DATE="@$(($(git -C "$wt" log -1 --format=%ct) + 100)) +0000" "$tdir/sync.sh" 212 212-ticket-scripts
  block "sync.sh 合併後沿用先前 trx 的核對失敗" '早於.*before-sync\.trx' \
    "$wt/scripts/tickets/check-scenarios.sh" main "$wt/.scratch/trx"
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
  write_results "$wt" 'N.甲Feature|甲|Passed'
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
  mkdir -p "$wt/tests/Demo.Tests/Features"
  printf 'Feature: 併回功能\n  Scenario: 併回情境\n    Given 一步\n' >"$wt/tests/Demo.Tests/Features/G.feature"
  git -C "$wt" add work.txt tests
  git -C "$wt" commit -q -m "feat: work" -m "Bundle: #212"

  local wt_head main_head
  wt_head=$(git -C "$wt" rev-parse HEAD)
  main_head=$(git -C "$repo" rev-parse main)

  local scenario='Demo.Tests.Features.併回功能Feature|併回情境|Passed'
  write_ok_report() {
    write_results "$wt" "$scenario"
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

  # 3b. 併回前強制核對情境（#215 D4）；從主目錄呼叫，須比對 worktree 而不是 main
  write_ok_report "$wt_head"
  write_results "$wt" 'Demo.Tests.Features.併回功能Feature|別的情境|Passed'
  block "新情境不在 trx 時中止並列出名稱" '缺少.*併回情境' "$tdir/finish.sh" 212 212-guard
  assert_untouched "情境沒跑"
  write_ok_report "$wt_head"; rm -rf "$wt/.scratch/trx"
  block "沒有 .scratch/trx 時中止" '找不到結果檔.*trx' "$tdir/finish.sh" 212 212-guard
  assert_untouched "缺 trx"
  write_ok_report "$wt_head"; rm -f "$wt/test-results/results.json"
  block "沒有 test-results/results.json 時中止" '找不到結果檔.*results\.json' "$tdir/finish.sh" 212 212-guard
  assert_untouched "缺 results.json"
  write_ok_report "$wt_head"
  make_results trx "$wt/.scratch/trx/all.trx" -60 "$wt" "$scenario"
  block "trx 早於 HEAD 時中止" '早於.*all\.trx' "$tdir/finish.sh" 212 212-guard
  assert_untouched "舊 trx"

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
  block "備份失敗時中止且不刪 worktree" 'cp:|Permission denied' "$tdir/finish.sh" 212 212-guard
  allow "備份失敗後 worktree 仍存在" test -d "$wt"
  chmod 755 "$repo/.scratch/reports/212"
  rm -rf "$repo/.scratch/reports/212"

  # 8. 已併入 main 後，即使他單推進 main，重跑 finish.sh 仍可續跑清除與關單
  git -C "$repo" merge --ff-only "yaochangyu/212-guard" >/dev/null 2>&1
  git -C "$repo" commit -q --allow-empty -m "他單推進 main"
  rm -rf "$wt/.scratch/trx" "$wt/test-results"
  allow "已併回後 main 再前進時重跑 finish.sh 可續跑完成" "$tdir/finish.sh" 212 212-guard
  allow "續跑後 worktree 已移除" test ! -e "$wt"
  allow "續跑後已關單" grep -q '^issue close 212' "$calls/gh.log"

  # 9. 改到 spec 且核對齊全可併回；清單指令沒有隔離設定就失敗，證明有載入 .scratch/env.sh
  wt="$repo/213-spec"
  git -C "$repo" worktree add -q "$wt" -b "yaochangyu/213-spec" main
  mkdir -p "$wt/e2e/specs" "$wt/.scratch"
  echo "test('頁面', () => {})" >"$wt/e2e/specs/p.spec.ts"
  git -C "$wt" add e2e && git -C "$wt" commit -q -m "feat: spec" -m "Bundle: #213"
  write_ok_report "$(git -C "$wt" rev-parse HEAD)"
  make_results json "$wt/test-results/results.json" 60 "$wt" 'p.spec.ts|頁面|expected'
  cp "$wt/test-results/results.json" "$SEG/list.json"
  cat >"$SEG/bin/pw-list" <<'EOF'
#!/usr/bin/env bash
[ -n "${E2E_COMPOSE_PROJECT:-}" ] || { echo "缺少 E2E_COMPOSE_PROJECT" >&2; exit 1; }
cat "${FAKE_PW_LIST:?}"
EOF
  chmod +x "$SEG/bin/pw-list"
  make_results trx "$wt/.scratch/trx/all.trx" 60 "$wt"
  block "後端執行數為 0 時 finish.sh 中止" '後端 執行數為 0' \
    env PLAYWRIGHT_LIST_CMD="$SEG/bin/pw-list" FAKE_PW_LIST="$SEG/list.json" "$tdir/finish.sh" 213 213-spec
  allow "後端執行數為 0 時不併回" bash -c "! git -C '$repo' merge-base --is-ancestor yaochangyu/213-spec main"
  make_results trx "$wt/.scratch/trx/all.trx" 60 "$wt" "$scenario"
  allow "改到 spec 且核對齊全時可併回（載入 env.sh）" \
    env PLAYWRIGHT_LIST_CMD="$SEG/bin/pw-list" FAKE_PW_LIST="$SEG/list.json" "$tdir/finish.sh" 213 213-spec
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
  allow "orca-ticket-flow.md 寫明併回前的 trx 參數、env.sh 與只傳 results.json（#215）" has_all "$flow_doc" \
    '<完整測試>.*第 8 節' '^# .*source \.scratch/env\.sh' '^# .*只傳 test-results/results\.json'
  local forbidden='(/home/|/tmp/claude-|C:\\Users\\|wsl\.localhost|ghp_[A-Za-z0-9]+|glpat-[A-Za-z0-9]+|BEGIN [A-Z ]*PRIVATE KEY|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})'
  local hits rc
  hits=$(grep -nE "$forbidden" "${targets[@]}" 2>&1); rc=$?
  if [ "$rc" = 1 ]; then
    report 0 "腳本與文件不含個人路徑、Windows 路徑、email、憑證" ""
  else
    report 1 "腳本與文件不含個人路徑、Windows 路徑、email、憑證" "rc=$rc $hits"
  fi
}

# 假的測試結果（格式取自 Reqnroll 3.3.4 + xUnit 2.9.3 實際產出的 trx 與 Playwright JSON 報告）
# 用法：make_results <trx|json> <輸出檔> <相對 HEAD commit 時間的秒數> <repo> [列...]
#   trx 列：<類別>|<testName>|<Passed|Failed|NotExecuted>[|<dll 名>]
#   json 列：<spec 檔>|<標題，describe 以 >> 分隔>|<expected|skipped|unexpected>
make_results() {
  python3 - "$@" <<'PY'
import datetime, json, os, subprocess, sys
from xml.sax.saxutils import quoteattr as q
kind, out, offset, repo, *rows = sys.argv[1:]
ct = int(subprocess.check_output(["git", "-C", repo, "log", "-1", "--format=%ct"]))
start = datetime.datetime.fromtimestamp(ct + int(offset), datetime.timezone.utc).isoformat()
rows = [r.split("|") for r in rows]
if kind == "json":
    suites = []
    for i, (f, title, st) in enumerate(rows):
        *describes, title = title.split(">>")
        level = suites
        for name in [f, *describes]:
            node = next((s for s in level if s["title"] == name), None)
            if node is None:
                node = {"title": name, "file": f, "specs": [], "suites": []}
                level.append(node)
            level = node["suites"]
        node["specs"].append({"title": title, "file": f, "line": i + 1, "tests": [{"status": st}]})
    body = json.dumps({"stats": {"startTime": start}, "suites": suites}, ensure_ascii=False)
else:
    results = "".join(f'<UnitTestResult testId="{i}" testName={q(r[1])} outcome="{r[2]}"/>' for i, r in enumerate(rows))
    defs = "".join(f'<UnitTest id="{i}" name={q(r[1])} storage="/x/bin/debug/net10.0/{r[3] if len(r) > 3 else "demo.tests.dll"}">'
                   f'<TestMethod className={q(r[0])} name="m"/></UnitTest>' for i, r in enumerate(rows))
    done = sum(r[2] != "NotExecuted" for r in rows)
    # 篩選不到任何測試時，實際的 trx 沒有 Results 與 TestDefinitions
    lists = f"<Results>{results}</Results><TestDefinitions>{defs}</TestDefinitions>" if rows else ""
    body = ('\ufeff<?xml version="1.0" encoding="utf-8"?>'
            '<TestRun xmlns="http://microsoft.com/schemas/VisualStudio/TeamTest/2010">'
            f'<Times creation="{start}" start="{start}" finish="{start}"/>{lists}'
            f'<ResultSummary outcome="Completed"><Counters total="{len(rows)}" executed="{done}"/></ResultSummary></TestRun>')
os.makedirs(os.path.dirname(out), exist_ok=True)
open(out, "w", encoding="utf-8").write(body)
PY
}

write_results() { # <worktree> <trx 列...>：併回前核對所需的 env.sh、trx 與 results.json
  local wt=$1; shift
  rm -rf "$wt/.scratch/trx"
  make_results trx "$wt/.scratch/trx/all.trx" 60 "$wt" "$@"
  make_results json "$wt/test-results/results.json" 60 "$wt" 'a.spec.ts|甲|expected'
  bash "$TICKETS_DIR/env.sh" 212 >"$wt/.scratch/env.sh"
}

# 情境核對三段共用：暫存 repo 加一個測試專案；呼叫端的 repo、r、check、features 會被設定
scenario_repo() {
  setup_sandbox "$SEG"
  repo=$SEG/repo r=$SEG/results
  check="$repo/scripts/tickets/check-scenarios.sh"
  features="$repo/tests/Demo.Tests/Features"
  mkdir -p "$r" "$features" "$repo/e2e/specs"
  echo '<Project/>' >"$repo/tests/Demo.Tests/Demo.Tests.csproj"
}

commit_all() { git -C "$repo" add -A && git -C "$repo" commit -q --allow-empty -m "$1"; }
trx() { local name=$1 offset=$2; shift 2; make_results trx "$r/$name.trx" "$offset" "$repo" "$@"; }

seg_scenarios_trx() {
  echo "== 情境執行核對：比對與結果（#215）"
  local repo r check features
  scenario_repo

  cat >"$features/A.feature" <<'EOF'
Feature: 甲功能
  Scenario: 舊情境
    Given 一步

  Scenario: 改步驟情境
    Given 原本的步驟

  Scenario: 舊名情境
    Given 改名前後相同的步驟
EOF
  cat >"$features/B.feature" <<'EOF'
Feature: 乙功能
  Scenario: 乙的舊情境
    Given 一步
EOF
  commit_all "base features"
  git -C "$repo" checkout -q -b ticket

  cat >"$features/A.feature" <<'EOF'
Feature: 甲功能
  Scenario: 舊情境
    Given 一步

  Scenario: 改步驟情境
    Given 修改後的步驟

  Scenario: 改名情境
    Given 改名前後相同的步驟

  Scenario: 同名情境
    Given 一步

  Scenario Outline: 大綱情境
    Given 值 "<值>"
    Examples:
      | 值 |
      | 甲 |
      | 甲 |
    @second
    Examples:
      | 值 |
      | 乙 |

  Rule: 某規則
    Scenario: 規則內情境：全形（括號）與 "引號"
      Given 一步
EOF
  cat >>"$features/B.feature" <<'EOF'

  Scenario: 同名情境
    Given 一步
EOF
  mkdir -p "$features/子目錄"
  printf 'Feature: 丙功能\n  Scenario: 子目錄情境\n    Given 一步\n' >"$features/子目錄/中文.feature"
  commit_all "ticket scenarios"

  local a=Demo.Tests.Features.甲功能Feature b=Demo.Tests.Features.乙功能Feature
  local modified="$a|改步驟情境|Passed" renamed="$a|改名情境|Passed" same_a="$a|同名情境|Passed"
  local row1="$a|大綱情境(值: \"甲\", __pickleIndex: \"0\", exampleTags: [])|Passed"
  local row2="$a|大綱情境(值: \"甲\", __pickleIndex: \"1\", exampleTags: [])|Passed"
  local row3="$a|大綱情境(值: \"乙\", __pickleIndex: \"2\", exampleTags: [\"second\"])|Passed"
  local rule="$a|規則內情境：全形（括號）與 \"引號\"|Passed" same_b="$b|同名情境|Passed"
  local sub_dir="Demo.Tests.Features.子目錄.丙功能Feature|子目錄情境|Passed"
  local all=("$modified" "$renamed" "$same_a" "$row1" "$row2" "$row3" "$rule" "$same_b" "$sub_dir")

  without() { local x; for x in "${all[@]}"; do [ "$x" = "$1" ] || printf '%s\n' "$x"; done; }
  missing_all() { # <名稱> <trx>：須失敗且本單情境全部列為缺少
    local label=$1 file=$2 out rc n ok=0
    out=$(bash "$check" main "$file" 2>&1); rc=$?
    [ "$rc" != 0 ] || ok=1
    for n in 改步驟情境 改名情境 同名情境 大綱情境 規則內情境 子目錄情境; do
      grep -qE "缺少.*$n" <<<"$out" || ok=1
    done
    report "$ok" "$label" "rc=$rc $out"
  }

  trx all 60 "${all[@]}"
  allow "fixture：假 trx 是合法 XML" python3 -c 'import sys,xml.etree.ElementTree as E; E.parse(sys.argv[1])' "$r/all.trx"

  local out rc
  out=$(bash "$check" main "$r/all.trx" 2>&1); rc=$?
  report "$((rc != 0))" "核對：新增、改名、修改、Outline、Rule 全部通過時結束碼 0" "rc=$rc $out"
  local ok=0 name
  [ "$rc" = 0 ] || ok=1
  for name in 改步驟情境 改名情境 同名情境 大綱情境 規則內情境 子目錄情境; do grep -q "$name" <<<"$out" || ok=1; done
  grep -qE '舊情境|乙的舊情境' <<<"$out" && ok=1
  report "$ok" "核對：列出本單情境名稱與結果，不含未修改的情境" "$out"
  trx same-second 0 "${all[@]}"
  allow "核對：測試開始於 commit 同一秒不擋" bash "$check" main "$r/same-second.trx"

  mapfile -t rows < <(without "$rule")
  trx first 60 "${rows[@]}"; trx second 60 "$rule"
  allow "核對：多個 trx 合併計算" bash "$check" main "$r/first.trx" "$r/second.trx"
  mkdir -p "$r/dir" && cp "$r/first.trx" "$r/second.trx" "$r/dir/"
  allow "核對：可傳結果目錄" bash "$check" main "$r/dir"

  trx zero 60
  block "核對：打錯篩選關鍵字（執行數 0）失敗" '執行數為 0' bash "$check" main "$r/zero.trx"
  missing_all "核對：執行數 0 仍列出缺少的名稱" "$r/zero.trx"
  trx typo 60 "$a|舊情境|Passed"
  missing_all "核對：篩選只跑到舊情境時列出全部缺少的名稱" "$r/typo.trx"
  mapfile -t rows < <(without "$renamed")
  trx noname 60 "${rows[@]}" "$a|舊名情境|Passed"
  block "核對：改名後的情境沒跑（只有舊名）" '缺少.*改名情境' bash "$check" main "$r/noname.trx"
  mapfile -t rows < <(without "$row3")
  trx outline 60 "${rows[@]}"
  block "核對：Outline 少跑一列" '大綱情境.*2/3' bash "$check" main "$r/outline.trx"
  mapfile -t rows < <(without "$row2")
  trx twice1 60 "${rows[@]}"; trx twice2 60 "$row1"
  block "核對：同一列出現在兩個 trx 不重複計算" '大綱情境.*2/3' bash "$check" main "$r/twice1.trx" "$r/twice2.trx"
  mapfile -t rows < <(without "$same_b")
  trx samename 60 "${rows[@]}"
  block "核對：同名情境只跑一個，指出是哪個 feature" '缺少.*B\.feature.*同名情境' bash "$check" main "$r/samename.trx"
  mapfile -t rows < <(without "$sub_dir")
  trx nosub 60 "${rows[@]}"
  block "核對：子目錄的中文檔名 feature 不可略過" '缺少.*中文\.feature' bash "$check" main "$r/nosub.trx"
  mapfile -t rows < <(without "$modified")
  trx skipped 60 "${rows[@]}" "$a|改步驟情境|NotExecuted"
  block "核對：略過的情境失敗" '略過.*改步驟情境' bash "$check" main "$r/skipped.trx"
  trx failed 60 "${rows[@]}" "$a|改步驟情境|Failed"
  block "核對：未通過的情境失敗" '失敗.*改步驟情境' bash "$check" main "$r/failed.trx"
  trx old -60 "${all[@]}"
  block "核對：舊 trx（早於 HEAD commit 時間）失敗" '早於.*old\.trx' bash "$check" main "$r/old.trx"
  block "核對：舊 trx 混在新 trx 之中仍失敗" '早於.*old\.trx' bash "$check" main "$r/all.trx" "$r/old.trx"
  block "核對：trx 不存在失敗" '找不到.*nope\.trx' bash "$check" main "$r/nope.trx"
  mkdir -p "$r/empty"
  block "核對：結果目錄沒有任何結果檔失敗" '找不到' bash "$check" main "$r/empty"
  block "核對：沒給結果檔顯示用法" '用法' bash "$check" main
  block "核對：比對基準不存在失敗" '基準.*no-such-ref' bash "$check" no-such-ref "$r/all.trx"

  # 分支建立後 main 改了舊情境又新增他單情境：本單不必跑他單的
  git -C "$repo" checkout -q main
  sed -i 's/Given 一步/Given 他單改過的步驟/' "$features/B.feature"
  printf '\n  Scenario: 他單情境\n    Given 一步\n' >>"$features/B.feature"
  commit_all "other ticket"
  git -C "$repo" checkout -q ticket
  trx all 60 "${all[@]}"
  allow "核對：比對起點是 merge-base，不要求他單情境" bash "$check" main "$r/all.trx"
  block "核對：main 前進後本單情境仍不可漏" '缺少.*改步驟情境' bash "$check" main "$r/typo.trx"
}

seg_scenarios_parse() {
  echo "== 情境執行核對：語法、比對範圍與未提交變更（#215）"
  local repo r check features
  scenario_repo
  local f="$features/P.feature" c=Demo.Tests.Features.丁功能Feature
  cat >"$f" <<'EOF'
@area
Feature: 丁功能
  身分：會員
  這是描述文字

  Scenario: 有附件
    Given 內容
      """
      # 原本的井字行
      """

  @tagged
  Scenario: 有標籤
    Given 一步

  Scenario Outline: 有例子
    Given 值 "<值>"
    Examples:
      | 值 |
      | 甲 |
EOF
  commit_all "base"
  local tip
  tip=$(git -C "$repo" rev-parse HEAD)
  local other="N.別的Feature|別的|Passed" added="$c|新的|Passed"

  # 每例：改檔 → commit → 核對（基準為改動前）→ 還原
  restore() { git -C "$repo" reset -q --hard "$tip"; git -C "$repo" clean -qfd -- apps tests e2e; }
  changed_case() { # <block|allow> <名稱> <樣式> [trx 列...]
    local mode=$1 name=$2 pattern=$3; shift 3
    commit_all "case"
    trx case 60 "$@"
    if [ "$mode" = block ]; then
      block "$name" "$pattern" bash "$check" "$tip" "$r/case.trx"
    else
      allow "$name" bash "$check" "$tip" "$r/case.trx"
    fi
    restore
  }
  add_scenario() { printf '\n  Scenario: 新的\n    Given 一步\n' >>"$f"; }

  add_scenario
  changed_case allow "核對：含描述文字的 feature 可正常核對" - "$added"
  sed -i '1i# language: zh-TW' "$f"
  changed_case block "核對：# language: 直接失敗" 'P\.feature.*language' "$other"
  printf '\n  Example: 另一種寫法\n    Given 一步\n' >>"$f"
  changed_case block "核對：Example: 視為無法辨識" 'P\.feature.*Example:' "$other"
  sed -i '/這是描述文字/a\  Example: 藏在描述裡' "$f"
  changed_case block "核對：描述中的「英文加冒號」行失敗" 'P\.feature.*Example:' "$other"
  printf '\n  Scenario Template: 範本\n    Given 一步\n' >>"$f"
  changed_case block "核對：Scenario Template: 視為無法辨識" 'P\.feature.*Scenario Template:' "$other"
  printf '\n  Scenario Outline: 別名\n    Given <值>\n    Scenarios:\n      | 值 |\n      | 甲 |\n' >>"$f"
  changed_case block "核對：Scenarios: 視為無法辨識" 'P\.feature.*Scenarios:' "$other"
  printf '\n  Scenario Outline: 空的\n    Given <值>\n    Examples:\n      | 值 |\n' >>"$f"
  changed_case block "核對：Examples 沒有資料列不可算通過" '(缺少|失敗).*空的 \(0/0\)' "$other"
  sed -i 's/^@area$/@area @more/' "$f"
  changed_case block "核對：只改 Feature 標籤，整個 feature 都要跑" '缺少.*有附件' "$other"
  sed -i 's/@tagged/@retagged/' "$f"
  changed_case block "核對：只改情境標籤也要跑" '缺少.*有標籤' "$other"
  sed -i 's/| 甲 |/| 丙 |/' "$f"
  changed_case block "核對：只改 Examples 的值也要跑" '缺少.*有例子' "$other"
  sed -i 's/# 原本的井字行/# 改過的井字行/' "$f"
  changed_case block "核對：docstring 內的 # 行有改也算修改" '缺少.*有附件' "$other"
  sed -i 's/Feature: 丁功能/Feature: 戊功能/' "$f"
  changed_case block "核對：只改 Feature 標題，整個 feature 都要跑" '缺少.*有標籤' "$other"
  printf '\n  Scenario Outline: 新\n    Given <值>\n    Examples:\n      | 值 |\n      | 甲 |\n\n  Scenario: 新(特殊)\n    Given 一步\n' >>"$f"
  changed_case block "核對：名稱相近的情境不可誤算給 Outline" '缺少.*: 新 \(0/1\)' "$c|新(特殊)|Passed"
  printf '\n  Scenario: 新的\n    Given 內容\n      """\n      @tag\n      Scenario: 假的\n      """\n' >>"$f"
  changed_case allow "核對：docstring 內的 Scenario: 不是情境" - "$added"

  mkdir -p "$repo/tests/Other.Tests/Features"
  add_scenario
  printf 'Feature: 丁功能\n  Scenario: 新的\n    Given 一步\n' >"$repo/tests/Other.Tests/Features/P.feature"
  changed_case block "核對：不同測試專案的同名情境分開比對" '缺少.*Other\.Tests.*新的' "$added"

  printf '\n  Scenario: 帶例子\n    Given <值>\n    Examples:\n      | 值 |\n      | 甲 |\n' >>"$f"
  changed_case allow "核對：Scenario: 搭配 Examples: 比對帶參數的名稱" - "$c|帶例子(值: \"甲\", exampleTags: [])|Passed"
  mkdir -p "$features/子"
  add_scenario
  printf 'Feature: 丁功能\n  Scenario: 新的\n    Given 一步\n' >"$features/子/Q.feature"
  changed_case block "核對：同專案不同資料夾的同名情境分開比對" '缺少.*子/Q\.feature.*新的' "$added"
  add_scenario; add_scenario
  changed_case block "核對：同檔情境重名直接失敗" 'P\.feature.*重複.*新的' "$added"
  sed -i '/Examples:/i\    @ex' "$f"
  changed_case block "核對：只改 Examples 標籤也要跑" '缺少.*有例子' "$other"
  cp "$f" "$features/大寫.FEATURE"
  changed_case block "核對：大寫副檔名直接失敗" '大寫\.FEATURE' "$other"
  local spec
  for spec in x.test.ts x.spec.js; do
    mkdir -p "$repo/e2e/specs" && echo x >"$repo/e2e/specs/$spec"
    changed_case block "核對：e2e/specs 的 $spec 直接失敗" "spec\.ts.*$spec" "$other"
  done
  mkdir -p "$repo/e2e/specs" && echo x >"$repo/e2e/specs/helper.ts"
  changed_case allow "核對：e2e/specs 的共用程式不是測試檔" - "$other"

  # 舊版有不支援的語法、本單修掉：當成沒有舊版，整個 feature 都要跑
  local clean=$tip
  printf '\n  Example: 舊寫法\n    Given 一步\n' >>"$f"
  commit_all "unsupported"
  tip=$(git -C "$repo" rev-parse HEAD)
  sed -i 's/Example: 舊寫法/Scenario: 舊寫法/' "$f"
  changed_case block "核對：修掉舊版不支援語法時整個 feature 都要跑" '缺少.*有附件' "$other"
  sed -i 's/Example: 舊寫法/Scenario: 舊寫法/' "$f"
  changed_case allow "核對：修掉舊版不支援語法的單可以通過" - \
    "$c|有附件|Passed" "$c|有標籤|Passed" "$c|有例子(值: \"甲\")|Passed" "$c|舊寫法|Passed"
  tip=$clean
  restore

  # Rule 的標籤與 Background 只算在該 Rule 底下
  printf '\n  @rtag\n  Rule: 某規則\n    Background:\n      Given 規則前置\n\n    Scenario: 規則內\n      Given 一步\n' >>"$f"
  commit_all "rule"
  tip=$(git -C "$repo" rev-parse HEAD)
  sed -i 's/@rtag/@rtag2/' "$f"
  changed_case block "核對：只改 Rule 標籤，底下情境要跑" '缺少.*規則內' "$other"
  sed -i 's/規則前置/改過的前置/' "$f"
  changed_case allow "核對：Rule 內 Background 不影響 Rule 外情境" - "$c|規則內|Passed"
  tip=$clean
  restore

  echo '<TestRun' >"$r/broken.trx"
  echo '{' >"$r/broken.json"
  local ext out rc
  for ext in trx json; do
    out=$(bash "$check" "$tip" "$r/broken.$ext" 2>&1); rc=$?
    [ "$rc" != 0 ] && grep -q "損毀.*broken\.$ext" <<<"$out" && ! grep -q Traceback <<<"$out"
    report "$?" "核對：損毀的 $ext 印可讀訊息" "rc=$rc $out"
  done

  trx skip-only 60 "$c|有標籤|NotExecuted"
  block "核對：只有略過的結果視為執行數 0" '執行數為 0' bash "$check" "$tip" "$r/skip-only.trx"
  make_results json "$r/skip-only.json" 60 "$repo" 'a.spec.ts|甲|skipped'
  block "核對：Playwright 全部略過視為執行數 0" '執行數為 0' bash "$check" "$tip" "$r/skip-only.json"

  # 未提交的變更不在 HEAD 內，會漏核對
  trx any 60 "$other"
  echo 'Feature: 未追蹤' >"$features/未追蹤.feature"
  block "核對：tests/ 有未追蹤檔失敗" '未提交' bash "$check" "$tip" "$r/any.trx"
  block "核對：未提交清單含檔名" '未追蹤\.feature' bash "$check" "$tip" "$r/any.trx"
  restore
  add_scenario
  block "核對：已追蹤的 feature 修改未提交失敗" '未提交' bash "$check" "$tip" "$r/any.trx"
  restore
  mkdir -p "$repo/e2e/specs" && echo x >"$repo/e2e/specs/s.spec.ts" && git -C "$repo" add e2e
  block "核對：e2e/ 已 add 未 commit 失敗" '未提交' bash "$check" "$tip" "$r/any.trx"
  restore
  mkdir -p "$repo/apps" && echo x >"$repo/apps/x.cs"
  block "核對：apps/ 有變更失敗" '未提交' bash "$check" "$tip" "$r/any.trx"
  restore
  echo x >>"$repo/docs/auth-platform-spec-guide.html"
  mkdir -p "$repo/.scratch" && echo x >"$repo/.scratch/note"
  allow "核對：只有 docs/ 與 .scratch/ 有變更時通過" bash "$check" "$tip" "$r/any.trx"
}

seg_scenarios_pw() {
  echo "== 情境執行核對：Background 與 Playwright（#215）"
  local repo r check features
  scenario_repo
  printf 'Feature: 乙功能\n  Scenario: 乙的舊情境\n    Given 一步\n' >"$features/B.feature"
  commit_all "base"
  git -C "$repo" branch before-background
  sed -i '1a\  Background:\n    Given 新增的前置\n' "$features/B.feature"
  commit_all "background"
  local same="Demo.Tests.Features.乙功能Feature|別的|Passed"
  trx bg 60 "$same"
  block "核對：Background 修改時整個 feature 的情境都要跑" '缺少.*乙的舊情境' bash "$check" before-background "$r/bg.trx"
  # 本單沒有新增或修改情境（如純重構）：有跑到測試即通過
  commit_all "refactor"
  trx any 60 "$same"
  allow "核對：沒有新增或修改情境且執行數大於 0 時通過" bash "$check" HEAD~1 "$r/any.trx"

  # Playwright：本單改到的 spec 檔內所有測試都須執行且通過
  git -C "$repo" branch before-spec
  cat >"$SEG/bin/pw-list" <<'EOF'
#!/usr/bin/env bash
cat "${FAKE_PW_LIST:?}"
exit "${FAKE_PW_RC:-0}"
EOF
  chmod +x "$SEG/bin/pw-list"
  export PLAYWRIGHT_LIST_CMD="$SEG/bin/pw-list" FAKE_PW_LIST="$r/list.json"
  printf "for (const v of ['甲','乙']) test(\`參數 \${v}\`, () => {})\n" >"$repo/e2e/specs/new.spec.ts"
  commit_all "ticket spec"
  trx all 60 "$same"
  pw() { local name=$1 offset=$2; shift 2; make_results json "$r/$name.json" "$offset" "$repo" "$@"; }
  run_pw() { bash "$check" before-spec "$r/all.trx" "$@"; }
  local one='new.spec.ts|參數 甲|expected' two='new.spec.ts|群組>>參數 乙|expected'
  pw list 0 'new.spec.ts|參數 甲|skipped' 'new.spec.ts|群組>>參數 乙|skipped'
  pw pw 60 "$one" "$two"
  allow "核對：改到的 spec 全部通過（含 describe）" run_pw "$r/pw.json"
  block "核對：改到 spec 卻沒有 Playwright 結果" '缺少.*new\.spec\.ts' run_pw
  pw pw-one 60 "$one"
  block "核對：describe 內少跑一個測試" '缺少.*參數 乙' run_pw "$r/pw-one.json"
  pw pw-skip 60 "$one" 'new.spec.ts|群組>>參數 乙|skipped'
  block "核對：spec 測試被略過" '略過.*參數 乙' run_pw "$r/pw-skip.json"
  pw pw-fail 60 "$one" 'new.spec.ts|群組>>參數 乙|unexpected'
  block "核對：spec 測試未通過" '失敗.*參數 乙' run_pw "$r/pw-fail.json"
  pw pw-old -60 "$one" "$two"
  block "核對：舊的 Playwright 結果失敗" '早於.*pw-old\.json' run_pw "$r/pw-old.json"
  pw list 0 'other.spec.ts|別的|skipped'
  block "核對：清單不含改到的 spec 時失敗" '清單.*new\.spec\.ts' run_pw "$r/pw.json"
  pw list 0 'new.spec.ts|參數 甲|skipped' 'new.spec.ts|群組>>參數 乙|skipped'
  FAKE_PW_RC=1 block "核對：清單指令失敗" '清單取得失敗' run_pw "$r/pw.json"
  trx none 60
  block "核對：後端執行數為 0，Playwright 有跑仍失敗" '後端 執行數為 0' bash "$check" before-spec "$r/none.trx" "$r/pw.json"
  pw pw-allskip 60 'a.spec.ts|甲|skipped'
  block "核對：Playwright 全略過，trx 有跑仍失敗" 'Playwright 執行數為 0' bash "$check" HEAD "$r/all.trx" "$r/pw-allskip.json"
}

segments=(seg_lifecycle seg_finish_guards seg_env seg_lock seg_clock seg_scenarios_trx seg_scenarios_parse seg_scenarios_pw seg_hygiene)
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
