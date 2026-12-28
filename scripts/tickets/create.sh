#!/usr/bin/env bash
# 建立工單 worktree 與初始對話（步驟 1）。
# 用法：scripts/tickets/create.sh <單號> <slug> <提示詞檔> [--agent <a>] [--model <m>]
set -euo pipefail

[ $# -ge 3 ] || { echo "用法：$0 <單號> <slug> <提示詞檔> [--agent <a>] [--model <m>]" >&2; exit 2; }
N=$1; SLUG=$2; PROMPT_FILE=$3; shift 3
[ -f "$PROMPT_FILE" ] || { echo "找不到提示詞檔：$PROMPT_FILE" >&2; exit 2; }
grep -q '[^[:space:]]' "$PROMPT_FILE" || { echo "提示詞檔不可為空白：$PROMPT_FILE" >&2; exit 2; }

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

ISSUE_JSON=$(gh issue view "$N" --json title,body,comments) || {
  echo "create.sh 失敗：無法讀取工單 #$N（gh issue view 失敗）" >&2
  exit 1
}

COMMON_RULES="不使用互動提問工具（沒有人會回答）；不用 git stash；不可停止或刪除不是自己起的容器；.scratch 不提交；worktree 若缺 node_modules 先執行 npm ci（commit 前檢查需要）；不 push、不併回主分支、不關單；先讀 CLAUDE.md 與 .scratch/issue.md；回報開頭放 10 行內摘要（結論、各組數字、待決事項）。"
PROMPT="$(cat "$PROMPT_FILE")"$'\n'"$COMMON_RULES"

ORCA="${ORCA_CLI_COMMAND:-orca-ide}"
REPO_NAME=$(basename "$ROOT")
"$ORCA" worktree create --repo "name:$REPO_NAME" --name "$N-$SLUG" --issue "$N" --base-branch main --no-parent --agent "$AGENT" --model "$MODEL" --surface terminal --prompt "$PROMPT" --json </dev/null >"$OUT_JSON" 2>&1 || true

WT_PATH=$(python3 - "$OUT_JSON" <<'PY'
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
launch = r.get("launch") or {}
handle = (launch.get("outcome") or {}).get("handle")
if not handle:
    print("create.sh 失敗：對話未啟動（缺少 result.launch.outcome.handle）", file=sys.stderr)
    sys.exit(1)
p_outcome = (launch.get("prompt") or {}).get("outcome")
if p_outcome != "handed-to-terminal":
    print(f"create.sh 失敗：提示詞未送達（handle={handle}, prompt.outcome={p_outcome}）", file=sys.stderr)
    sys.exit(1)
wt_path = (r.get("worktree") or {}).get("path") or ""
print(f"ok path={wt_path} handle={handle}", file=sys.stderr)
print(wt_path)
PY
)
[ -n "$WT_PATH" ] || WT_PATH="$ROOT/$N-$SLUG"
mkdir -p "$WT_PATH/.scratch"
"$SCRIPT_DIR/env.sh" "$N" >"$WT_PATH/.scratch/env.sh"
if [ ! -f "$WT_PATH/.scratch/issue.md" ]; then
  python3 - "$ISSUE_JSON" "$N" >"$WT_PATH/.scratch/issue.md" <<'PY'
import json, sys
d = json.loads(sys.argv[1])
print(f"# #{sys.argv[2]} {d.get('title', '')}\n")
if d.get("body"):
    print(d["body"].strip())
for c in d.get("comments") or []:
    body = (c.get("body") or "").strip()
    if body:
        print(f"\n---\n{body}")
PY
fi
echo "ok path=$WT_PATH"