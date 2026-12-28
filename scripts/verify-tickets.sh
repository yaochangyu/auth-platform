#!/usr/bin/env bash
# 驗證 scripts/tickets/ 工單流程腳本（#212）。
# 全部在暫存 git repo 內以假的 orca-ide、gh、docker 執行，不碰真實的 Orca、GitHub、Docker 與主環境。
# 用法：bash scripts/verify-tickets.sh
set -uo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE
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

# 建立最小暫存 repo 與假工具（orca-ide、gh、docker、npm）
setup_sandbox() {
  local seg=$1
  local repo=$seg/repo
  local bin=$seg/bin
  local calls=$seg/calls
  mkdir -p "$repo" "$bin" "$calls"

  git init -q -b main "$repo"
  mkdir -p "$repo/docs/specs" "$repo/scripts"
  printf 'services:\n  identity-api:\n    image: scratch\n' >"$repo/docker-compose.yml"
  printf '{"name":"verify","private":true,"scripts":{"docs:build":"true"}}\n' >"$repo/package.json"
  printf '<html>old</html>\n' >"$repo/docs/auth-platform-spec-guide.html"
  printf 'openapi: 3.0.0\n' >"$repo/docs/specs/auth-platform-all-v1.yaml"
  printf '.scratch/\n' >"$repo/.gitignore"
  printf '212-*/\n' >>"$repo/.git/info/exclude"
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
    git -C "$REPO_ROOT" worktree add -q "$REPO_ROOT/$name" -b "yaochangyu/$name" main
    printf '{"ok":true,"result":{"worktree":{"path":"%s/%s"},"launch":{"outcome":{"handle":"term-create"},"prompt":"ok"}}}\n' "$REPO_ROOT" "$name"
    ;;
  "agent launch")
    printf '{"ok":true,"result":{"launch":{"outcome":{"handle":"term-launch"},"prompt":"ok"}}}\n'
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
    if [ "$del" = 1 ] && [ -n "$br" ]; then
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

  # 假的 gh：記錄參數
  cat >"$bin/gh" <<'EOF'
#!/usr/bin/env bash
printf '%s\n' "$*" >>"${FAKE_CALLS_DIR:?}/gh.log"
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
  export FAKE_CALLS_DIR="$calls"
  export FAKE_REPO_ROOT="$repo"

  local tdir="$repo/scripts/tickets"
  local prompt_file="$SEG/init-prompt.txt"
  echo "步驟 1 測試提示詞" >"$prompt_file"

  # 1. create.sh
  allow "create.sh 建立 worktree 與初始對話" "$tdir/create.sh" 212 ticket-scripts "$prompt_file"
  allow "create.sh 傳送正確 orca-ide 參數" grep -qE '^worktree create .*--name 212-ticket-scripts .*--issue 212 .*--base-branch main .*--agent claude .*--model sonnet' "$calls/orca-ide.log"
  allow "create.sh 產出紀錄於 .scratch" test -f "$repo/.scratch/tickets/212-create.json"

  local wt="$repo/212-ticket-scripts"
  if [ ! -d "$wt" ]; then
    report 1 "worktree 目錄已建立" "找不到 $wt"
    return
  fi
  report 0 "worktree 目錄已建立" ""

  # 2. dispatch.sh 五個階段
  allow "dispatch.sh review-test（預設 opus）" "$tdir/dispatch.sh" review-test 212 212-ticket-scripts --note "檢查邊界"
  allow "review-test 傳送 --model opus" grep -qE 'agent launch .*--worktree name:212-ticket-scripts .*--model opus' "$calls/orca-ide.log"
  allow "review-test 產生提示詞含 10 行內摘要規範" grep -q '10 行內摘要' "$wt/.scratch/prompt-review-test.txt"

  allow "dispatch.sh dev（預設 sonnet）" "$tdir/dispatch.sh" dev 212 212-ticket-scripts
  allow "dev 產生提示詞與啟動紀錄" test -f "$wt/.scratch/prompt-dev.txt" -a -f "$wt/.scratch/dev-launch.json"

  allow "dispatch.sh review-code（預設 opus，含變異測試）" "$tdir/dispatch.sh" review-code 212 212-ticket-scripts
  allow "review-code 提示詞納入 mutation-test.sh 與排隊鎖" grep -qE 'mutation-test\.sh.*lock\.sh|lock\.sh.*mutation-test\.sh' "$wt/.scratch/prompt-review-code.txt"

  allow "dispatch.sh fix（關閉舊 terminal，支援指定模型）" "$tdir/dispatch.sh" fix 212 212-ticket-scripts --close term-launch --tag fix1 --agent antigravity --model gemini-4-hydrogen-medium --note "修 #1"
  allow "fix 先關閉舊 terminal" grep -q '^terminal close --terminal term-launch' "$calls/orca-ide.log"
  allow "fix 使用指定 agent 與 model" grep -qE 'agent launch --agent antigravity .*--model gemini-4-hydrogen-medium' "$calls/orca-ide.log"
  allow "fix 產生 prompt-fix1.txt" test -f "$wt/.scratch/prompt-fix1.txt"

  allow "dispatch.sh merge（寫入 env.sh、時鐘檢查與排隊鎖）" "$tdir/dispatch.sh" merge 212 212-ticket-scripts --close term-launch
  allow "merge 寫入隔離設定 .scratch/env.sh" grep -q 'E2E_COMPOSE_PROJECT=auth-e2e-212' "$wt/.scratch/env.sh"
  allow "merge 提示詞包含 clock-check.sh 與 lock.sh" grep -q 'clock-check\.sh' "$wt/.scratch/prompt-merge.txt"

  # 3. sync.sh（含產生檔衝突自動解決 + 一般衝突中止）
  echo "main change" >"$repo/main-only.txt"
  echo "<html>main-generated</html>" >"$repo/docs/auth-platform-spec-guide.html"
  git -C "$repo" add -A && git -C "$repo" commit -q -m "main 前進"

  echo "<html>wt-generated</html>" >"$wt/docs/auth-platform-spec-guide.html"
  echo "feat" >"$wt/feat.txt"
  git -C "$wt" add -A && git -C "$wt" commit -q -m "feat: 實作" -m "Bundle: #212"

  allow "sync.sh 併入 main 並自動處理產出物衝突" "$tdir/sync.sh" 212 212-ticket-scripts
  allow "sync.sh 後 main 為 HEAD 祖先" git -C "$wt" merge-base --is-ancestor main HEAD
  allow "sync.sh 後工作目錄乾淨" test -z "$(git -C "$wt" status --porcelain)"

  # 3b. sync.sh 遇到一般檔案衝突應中止
  echo "main-conflict" >"$repo/conflict.txt"
  git -C "$repo" add conflict.txt && git -C "$repo" commit -q -m "main conflict"
  echo "wt-conflict" >"$wt/conflict.txt"
  git -C "$wt" add conflict.txt && git -C "$wt" commit -q -m "wt conflict" -m "Bundle: #212"
  block "sync.sh 一般檔案衝突中止" 'CONFLICT|衝突' "$tdir/sync.sh" 212 212-ticket-scripts
  git -C "$wt" merge --abort >/dev/null 2>&1 || true
  git -C "$wt" reset -q --hard HEAD~1
  git -C "$repo" reset -q --hard HEAD~1
  "$tdir/sync.sh" 212 212-ticket-scripts >/dev/null 2>&1 || true

  # 4. finish.sh 正常併回、清除、關單
  local wt_head
  wt_head=$(git -C "$wt" rev-parse HEAD)
  cat >"$wt/.scratch/merge.md" <<EOF
結論：通過
Commit: $wt_head
IdentityApi.Tests: 10 通過, 0 失敗, 0 略過
DeveloperApi.Tests: 5 通過, 0 失敗, 0 略過
AdminApi.Tests: 4 通過, 0 失敗, 0 略過
E2E.Tests: 3 通過, 0 失敗, 0 略過
npm run test:e2e: 8 通過, 0 失敗, 0 略過
EOF

  allow "finish.sh 正常併回、清除、關單" "$tdir/finish.sh" 212 212-ticket-scripts
  allow "finish.sh 備份報告至 .scratch/reports/212" test -f "$repo/.scratch/reports/212/merge.md"
  allow "finish.sh 將 worktree commit 併入 main" git -C "$repo" merge-base --is-ancestor "$wt_head" main
  allow "finish.sh 呼叫 docker compose down" grep -q 'compose -p auth-e2e-212 .*down -v --rmi local' "$calls/docker.log"
  allow "finish.sh 移除 worktree" test ! -e "$wt"
  allow "finish.sh 關閉 GitHub issue" grep -q '^issue close 212' "$calls/gh.log"
  allow "絕不執行 git push" test ! -e "$calls/git-push.log"
}

seg_finish_guards() {
  echo "== finish.sh 安全門檻（任一失敗皆中止且不動 main / worktree / 工單）"
  setup_sandbox "$SEG"
  local repo=$SEG/repo
  local calls=$SEG/calls
  export PATH="$SEG/bin:$PATH"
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
IdentityApi.Tests: 1 通過, 0 失敗, 0 略過
EOF
  }
  mkdir -p "$wt/.scratch"

  assert_untouched() {
    local label=$1
    allow "$label：main 未動" test "$(git -C "$repo" rev-parse main)" = "$main_head"
    allow "$label：worktree 未動" test -d "$wt" -a "$(git -C "$wt" rev-parse HEAD)" = "$wt_head"
    allow "$label：未關單" test ! -e "$calls/gh.log"
  }

  # 1. 沒有完整測試報告
  rm -f "$wt/.scratch/merge.md"
  block "缺 merge.md 中止" 'merge\.md|報告' "$tdir/finish.sh" 212 212-guard
  assert_untouched "缺報告"

  # 2. 報告不是全部通過
  cat >"$wt/.scratch/merge.md" <<EOF
結論：失敗
Commit: $wt_head
IdentityApi.Tests: 1 通過, 1 失敗, 0 略過
EOF
  block "報告未通過中止" '通過|失敗' "$tdir/finish.sh" 212 212-guard
  assert_untouched "報告失敗"

  # 3. 報告對應 commit 不是目前 HEAD
  write_ok_report "0000000000000000000000000000000000000000"
  block "報告 commit 不符 HEAD 中止" 'HEAD|commit|Commit' "$tdir/finish.sh" 212 212-guard
  assert_untouched "commit不符"

  # 4. worktree 工作目錄不乾淨
  write_ok_report "$wt_head"
  echo "dirty" >"$wt/dirty.txt"
  block "worktree 不乾淨中止" '乾淨|clean|status' "$tdir/finish.sh" 212 212-guard
  rm -f "$wt/dirty.txt"
  assert_untouched "wt不乾淨"

  # 4b. 主目錄工作目錄不乾淨
  echo "main-dirty" >"$repo/main-dirty.txt"
  block "主目錄不乾淨中止" '乾淨|clean|status' "$tdir/finish.sh" 212 212-guard
  rm -f "$repo/main-dirty.txt"
  assert_untouched "主目錄不乾淨"

  # 5. 目前不在 main
  git -C "$repo" checkout -q -b other-branch
  block "主目錄不在 main 中止" 'main' "$tdir/finish.sh" 212 212-guard
  git -C "$repo" checkout -q main
  assert_untouched "不在main"

  # 6. main 已前進
  git -C "$repo" commit -q --allow-empty -m "main 前進"
  local advanced_main
  advanced_main=$(git -C "$repo" rev-parse main)
  block "main 已前進中止" 'main|前進|ancestor|ff-only' "$tdir/finish.sh" 212 212-guard
  allow "main前進：main 未再變動" test "$(git -C "$repo" rev-parse main)" = "$advanced_main"
  allow "main前進：worktree 未動" test -d "$wt" -a "$(git -C "$wt" rev-parse HEAD)" = "$wt_head"
  allow "main前進：未關單" test ! -e "$calls/gh.log"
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
  echo "== 排隊鎖（互斥、失敗與 kill -9 釋放、逾時訊息）"
  local lock_sh="$TICKETS_DIR/lock.sh"
  if [ ! -f "$lock_sh" ]; then
    report 1 "lock.sh 存在" "找不到 $lock_sh"
    return
  fi

  export TICKET_LOCK_FILE="$SEG/test.lock"
  local seq_log="$SEG/seq.log"

  # 1. 兩個同時執行（e2e 與 mutation 共用鎖），後者須等待前者結束
  bash "$lock_sh" e2e -- bash -c "echo start >>'$seq_log'; sleep 0.4; echo end >>'$seq_log'" &
  local pid1=$!
  sleep 0.1
  bash "$lock_sh" mutation -- bash -c "echo waiter >>'$seq_log'" &
  local pid2=$!
  wait "$pid1" "$pid2"
  allow "排隊鎖：後者等待前者完成（e2e 與 mutation 共用鎖）" test "$(tr '\n' ',' <"$seq_log")" = "start,end,waiter,"

  # 2. 持有者失敗後自動釋放
  bash "$lock_sh" e2e -- bash -c "exit 42" >/dev/null 2>&1 || true
  allow "排隊鎖：持有者失敗後立即釋放" env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" mutation -- true

  # 3. 持有者被 kill -9 後自動釋放
  bash "$lock_sh" e2e -- sleep 30 &
  local kill_pid=$!
  sleep 0.15
  kill -9 "$kill_pid" 2>/dev/null || true
  wait "$kill_pid" 2>/dev/null || true
  allow "排隊鎖：持有者被 kill -9 後立即釋放" env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" e2e -- true

  # 4. 等待逾時有明確訊息
  bash "$lock_sh" e2e -- sleep 2 &
  local hold_pid=$!
  sleep 0.1
  block "排隊鎖：逾時中止並輸出明確訊息" '逾時|timeout' env TICKET_LOCK_TIMEOUT=1 bash "$lock_sh" mutation -- true
  kill "$hold_pid" 2>/dev/null || true
  wait "$hold_pid" 2>/dev/null || true
}

seg_clock() {
  echo "== 主機時鐘檢查（注入假時間、往回跳標明但不中止）"
  local clock_sh="$TICKETS_DIR/clock-check.sh"
  if [ ! -f "$clock_sh" ]; then
    report 1 "clock-check.sh 存在" "找不到 $clock_sh"
    return
  fi

  make_clock() {
    local name=$1 first=$2 second=$3
    local f="$SEG/clock-$name.sh"
    local st="$SEG/clock-$name.state"
    cat >"$f" <<EOF
#!/usr/bin/env bash
if [ ! -f "$st" ]; then
  touch "$st"
  echo "$first"
else
  echo "$second"
fi
EOF
    chmod +x "$f"
    echo "$f"
  }

  local c_ok c_eq c_back out rc
  c_ok=$(make_clock ok 1700000000000 1700000001000)
  out=$(TICKET_CLOCK_CMD="$c_ok" TICKET_CLOCK_INTERVAL=0 bash "$clock_sh" 2>&1); rc=$?
  allow "時鐘正常前進：exit 0 且不誤報警告" test "$rc" = 0 -a -z "$(grep -E '往回|backward|WARNING' <<<"$out" || true)"

  c_eq=$(make_clock eq 1700000000000 1700000000000)
  out=$(TICKET_CLOCK_CMD="$c_eq" TICKET_CLOCK_INTERVAL=0 bash "$clock_sh" 2>&1); rc=$?
  allow "時鐘不變：exit 0 且不誤報警告" test "$rc" = 0 -a -z "$(grep -E '往回|backward|WARNING' <<<"$out" || true)"

  c_back=$(make_clock back 1700000005000 1700000001000)
  out=$(TICKET_CLOCK_CMD="$c_back" TICKET_CLOCK_INTERVAL=0 bash "$clock_sh" 2>&1); rc=$?
  allow "時鐘往回跳：不中止（exit 0）且明確標明" test "$rc" = 0 -a -n "$(grep -E '往回跳|backward' <<<"$out" || true)"
}

seg_hygiene() {
  echo "== 靜態檢查（語法與無個人路徑／email／憑證／內網資訊）"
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

  local targets=("${sh_files[@]}" "$ROOT/docs/agents/orca-ticket-flow.md")
  local forbidden='(/home/|/tmp/claude-|ghp_[A-Za-z0-9]+|glpat-[A-Za-z0-9]+|BEGIN [A-Z ]*PRIVATE KEY|[A-Za-z0-9._%+-]+@[A-Za-z0-9.-]+\.[A-Za-z]{2,})'
  local hits
  hits=$(grep -nE "$forbidden" "${targets[@]}" || true)
  allow "腳本與文件不含個人路徑、email、憑證" test -z "$hits"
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
