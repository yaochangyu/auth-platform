#!/usr/bin/env bash
# 對既有 worktree 派工各階段對話（review-test / dev / review-code / fix / merge）。
# 用法：scripts/tickets/dispatch.sh <階段> <單號> <worktree名稱> [--agent <a>] [--model <m>] [--close <handle>] [--tag <t>] [--note <補充>]
set -euo pipefail

[ $# -ge 3 ] || {
  echo "用法：$0 <review-test|dev|review-code|fix|merge> <單號> <worktree名稱> [--agent <a>] [--model <m>] [--close <handle>] [--tag <t>] [--note <補充>]" >&2
  exit 2
}
STAGE=$1; N=$2; WT_NAME=$3; shift 3

case "$STAGE" in
  review-test|review-code) AGENT="claude"; MODEL="opus" ;;
  dev|fix|merge) AGENT="claude"; MODEL="sonnet" ;;
  *) echo "不認識的階段：$STAGE（僅支援 review-test / dev / review-code / fix / merge）" >&2; exit 2 ;;
esac

CLOSE_HANDLE="-"
TAG="$STAGE"
NOTE=""
while [ $# -gt 0 ]; do
  case "$1" in
    --agent) AGENT=$2; shift 2 ;;
    --model) MODEL=$2; shift 2 ;;
    --close) CLOSE_HANDLE=$2; shift 2 ;;
    --tag) TAG=$2; shift 2 ;;
    --note) NOTE=$2; shift 2 ;;
    *) echo "不認識的參數：$1" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
ROOT=$(git -C "$SCRIPT_DIR/../.." worktree list --porcelain | sed -n '1s/^worktree //p')
WT="$ROOT/$WT_NAME"
[ -d "$WT" ] || { echo "找不到 worktree 目錄：$WT（請先執行 create.sh）" >&2; exit 1; }
mkdir -p "$WT/.scratch"

ORCA="${ORCA_CLI_COMMAND:-orca-ide}"
if [ "$CLOSE_HANDLE" != "-" ]; then
  "$ORCA" terminal close --terminal "$CLOSE_HANDLE" --json </dev/null >/dev/null 2>&1 || true
fi

COMMON_RULES="不使用互動提問工具（沒有人會回答）；不用 git stash；不可停止或刪除不是自己起的容器；.scratch 不提交；worktree 若缺 node_modules 先執行 npm ci（commit 前檢查需要）；回報開頭放 10 行內摘要（結論、各組數字、待決事項）。"
PROMPT_FILE="$WT/.scratch/prompt-$TAG.txt"

case "$STAGE" in
  review-test)
    cat >"$PROMPT_FILE" <<EOF
先讀 CLAUDE.md、.scratch/issue.md（#$N 工單內容）與 .scratch/test.md，唯讀審查 #$N 的測試案例（git diff main..HEAD）：對照驗收條件、規格、ADR，找漏測、假綠、假紅與無法落地的步驟。每個問題直接裁定怎麼改，不要只列選項。${NOTE}
需要實跑時只跑本單相關測試（透過 scripts/tickets/lock.sh shared -- <指令> 排隊），不跑完整測試。先 source .scratch/env.sh（若無則 eval "\$(scripts/tickets/env.sh $N)"），用完清掉自己起的容器。
不修改任何檔案，只寫回報檔；不 commit、不 push、不開單。${COMMON_RULES}結論第一行寫「通過」或「需修正」，完成後先寫 .scratch/review-test.md.tmp，最後才 mv 成 .scratch/review-test.md。
EOF
    ;;
  dev)
    cat >"$PROMPT_FILE" <<EOF
#$N 的下一段：修正測試後實作（步驟 3）。先載入 ponytail 與 tdd skill，先讀 .scratch/issue.md、.scratch/test.md、.scratch/review-test.md。
1. 依 review-test.md 的裁定逐項修正測試，確認紅燈後單獨 commit。
2. 實作到本單測試全綠，由你直接做，不派子代理、不另開 worktree 或分支。${NOTE}
只跑本單相關測試（透過 scripts/tickets/lock.sh shared -- <指令> 排隊），不跑完整測試。執行測試前先 eval "\$(scripts/tickets/env.sh $N)"，用完清掉自己起的容器。
${COMMON_RULES}不 push、不併回主分支、不關單。commit 最後一行是 Bundle: #$N，不可有 Co-authored-by。完成後先寫 .scratch/dev.md.tmp，最後才 mv 成 .scratch/dev.md。
EOF
    ;;
  review-code)
    cat >"$PROMPT_FILE" <<EOF
使用 Skill 工具執行 code-review skill，固定點為 main，規格為 .scratch/issue.md（#$N）與連結規格。先讀 CLAUDE.md、.scratch/review-test.md、.scratch/dev.md。${NOTE}
只審查，不改任何檔案，只寫回報檔；不 commit、不 push、不開單。執行後端測試時用 scripts/tickets/lock.sh shared -- <指令>；執行變異測試（照 docs/agents/orca-ticket-flow.md 第 7 節）必須先 eval "\$(scripts/tickets/env.sh $N)" 並透過 scripts/tickets/lock.sh exclusive -- scripts/mutation-test.sh "\$(git merge-base main HEAD)" 排隊。
${COMMON_RULES}結論第一行寫「通過」或「需修正」，先寫 .scratch/review-code.md.tmp，最後才 mv 成 .scratch/review-code.md。
EOF
    ;;
  fix)
    cat >"$PROMPT_FILE" <<EOF
先載入 ponytail 與 tdd skill，讀 CLAUDE.md、.scratch/issue.md、.scratch/dev.md、.scratch/review-code.md。你只負責 #$N 的缺陷修正：${NOTE}
由你直接做，不派子代理、不另開 worktree 或分支。只跑本單相關測試（透過 scripts/tickets/lock.sh shared -- <指令> 排隊），執行測試前先 eval "\$(scripts/tickets/env.sh $N)"，用完清掉自己起的容器。
${COMMON_RULES}不 push、不併回主分支、不關單。commit 最後一行是 Bundle: #$N，不可有 Co-authored-by。完成後先寫 .scratch/$TAG.md.tmp，最後才 mv 成 .scratch/$TAG.md。
EOF
    ;;
  merge)
    "$SCRIPT_DIR/env.sh" "$N" >"$WT/.scratch/env.sh"
    rm -f "$WT/.scratch/merge.md"
    cat >"$PROMPT_FILE" <<EOF
你只負責 #$N 併回前的完整測試，不改程式、不 commit、不 push、不併回主分支、不關單。先讀 CLAUDE.md 與 README.md「執行瀏覽器端到端測試」。${NOTE}
隔離設定在 .scratch/env.sh。每一次執行 dotnet test、docker compose、npm run test:e2e 的指令，都必須在同一次呼叫先 source .scratch/env.sh，並確認 \$E2E_COMPOSE_PROJECT 與六個 E2E_*_PORT 都有值才執行。
開始前執行：scripts/tickets/clock-check.sh start .scratch/clock.state
1. 後端：scripts/tickets/lock.sh shared -- dotnet test AuthPlatform.slnx -m:1（含 E2E.Tests；-m:1 不可拿掉），輸出存 .scratch/full-dotnet.log。
2. 前端：必須等後端測試全部結束、Testcontainers 容器與網路移除後，才透過 scripts/tickets/lock.sh exclusive -- npm run test:e2e 執行瀏覽器測試，輸出存 .scratch/full-e2e.log。
有失敗時先保存證據（將 test-results/ 複製到 .scratch/test-results-1/）並重跑整組，解開 trace.zip 查 _failureText：只有證實 net::ERR_NETWORK_CHANGED 才算環境問題，其餘列為待查。
結束後清掉自己起的容器並執行：scripts/tickets/clock-check.sh check .scratch/clock.state（差距 > 2 秒時在報告標明）。
${COMMON_RULES}報告開頭放 10 行內摘要，須含「結論：通過」（或「結論：失敗」）、「Commit: <HEAD SHA>」，並逐一列出 IdentityApi.Tests、DeveloperApi.Tests、AdminApi.Tests、E2E.Tests、npm run test:e2e 的通過／失敗／略過數。先寫 .scratch/merge.md.tmp，最後才 mv 成 .scratch/merge.md。
EOF
    ;;
esac

LAUNCH_JSON="$WT/.scratch/$TAG-launch.json"
"$ORCA" agent launch --agent "$AGENT" --worktree "name:$WT_NAME" --model "$MODEL" --surface terminal --prompt "$(cat "$PROMPT_FILE")" --json </dev/null >"$LAUNCH_JSON" 2>&1 || true

python3 - "$LAUNCH_JSON" <<'PY'
import json, sys
raw = open(sys.argv[1], encoding="utf-8", errors="replace").read()
try:
    d = json.loads(raw)
except Exception as e:
    print(f"dispatch.sh 失敗：Orca 回傳非 JSON（{e}）：{raw[:400]}", file=sys.stderr)
    sys.exit(1)
if not d.get("ok"):
    print(f"dispatch.sh 失敗：Orca 回傳 ok=false（{d.get('error', '未知錯誤')}）", file=sys.stderr)
    sys.exit(1)
handle = ((d.get("result") or {}).get("outcome") or {}).get("handle")
if not handle:
    print("dispatch.sh 失敗：對話未啟動（缺少 result.outcome.handle）", file=sys.stderr)
    sys.exit(1)
print(f"ok handle={handle}")
PY
