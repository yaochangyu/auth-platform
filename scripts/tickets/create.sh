#!/usr/bin/env bash
# 建立工單 worktree 與初始對話（步驟 1）。
# 用法：scripts/tickets/create.sh <單號> <slug> [提示詞檔|-] [--agent <a>] [--model <m>]
set -euo pipefail

[ $# -ge 2 ] || { echo "用法：$0 <單號> <slug> [提示詞檔|-] [--agent <a>] [--model <m>]" >&2; exit 2; }
N=$1; SLUG=$2; shift 2
PROMPT_ARG="-"
if [ $# -gt 0 ] && [[ "$1" != --* ]]; then
  PROMPT_ARG=$1; shift
fi

AGENT="claude"
MODEL="sonnet"
while [ $# -gt 0 ]; do
  case "$1" in
    --agent) AGENT=$2; shift 2 ;;
    --model) MODEL=$2; shift 2 ;;
    *) echo "不認識的參數：$1" >&2; exit 2 ;;
  esac
done

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
ROOT=$(git -C "$SCRIPT_DIR/../.." worktree list --porcelain | sed -n '1s/^worktree //p')
OUT_DIR="$ROOT/.scratch/tickets"
OUT_JSON="$OUT_DIR/$N-create.json"
mkdir -p "$OUT_DIR"

PROMPT=""
if [ "$PROMPT_ARG" != "-" ]; then
  [ -f "$PROMPT_ARG" ] || { echo "找不到提示詞檔：$PROMPT_ARG" >&2; exit 2; }
  PROMPT=$(cat "$PROMPT_ARG")
fi

ORCA="${ORCA_CLI_COMMAND:-orca-ide}"
REPO_NAME=${REPO:-$(basename "$ROOT")}
"$ORCA" worktree create --repo "name:$REPO_NAME" --name "$N-$SLUG" --issue "$N" --base-branch main --no-parent --agent "$AGENT" --model "$MODEL" --surface terminal --prompt "$PROMPT" --json </dev/null >"$OUT_JSON" 2>&1 || true

python3 - "$OUT_JSON" <<'PY'
import json, sys
raw = open(sys.argv[1], encoding="utf-8", errors="replace").read()
try:
    d = json.loads(raw)
except Exception as e:
    print(f"create.sh 失敗：Orca 回傳非 JSON（{e}）：{raw[:400]}", file=sys.stderr)
    sys.exit(1)
if not d.get("ok"):
    print(f"create.sh 失敗：Orca 回傳 ok=false（{d.get('error', '未知錯誤')}）", file=sys.stderr)
    sys.exit(1)
r = d.get("result") or {}
handle = ((r.get("launch") or {}).get("outcome") or {}).get("handle")
if not handle:
    print("create.sh 失敗：對話未啟動（缺少 result.launch.outcome.handle）", file=sys.stderr)
    sys.exit(1)
print(f"ok path={(r.get('worktree') or {}).get('path')} handle={handle}")
PY
