#!/usr/bin/env bash
# 併回本機 main、清除容器與 worktree、關閉工單（絕不執行 git push）。
# 用法：scripts/tickets/finish.sh <單號> <worktree名稱>
set -euo pipefail

[ $# -eq 2 ] || { echo "用法：$0 <單號> <worktree名稱>" >&2; exit 2; }
N=$1; WT_NAME=$2

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
ROOT=$(git -C "$SCRIPT_DIR/../.." worktree list --porcelain | sed -n '1s/^worktree //p')
WT="$ROOT/$WT_NAME"
[ -d "$WT" ] || { echo "找不到 worktree：$WT" >&2; exit 1; }

BR=$(git -C "$WT" branch --show-current)
[ -n "$BR" ] && [ "$BR" != "main" ] || { echo "worktree 分支無效（$BR），中止併回" >&2; exit 1; }
[ "$(git -C "$ROOT" branch --show-current)" = "main" ] || { echo "主目錄不在 main 分支，請先切換到 main" >&2; exit 1; }
[ -z "$(git -C "$WT" status --porcelain)" ] || { echo "worktree 工作目錄不乾淨（有未提交或未追蹤檔案），請先處理：$WT" >&2; exit 1; }
[ -z "$(git -C "$ROOT" status --porcelain --untracked-files=no)" ] || { echo "主目錄（main）有已追蹤檔案未提交，請先清理後再併回" >&2; exit 1; }

git -C "$ROOT" merge-base --is-ancestor main "$BR" || {
  echo "main 已前進（main 非 $BR 的祖先），請先執行 sync.sh 並重跑完整測試" >&2
  exit 1
}

REPORT="$WT/.scratch/merge.md"
[ -f "$REPORT" ] || { echo "缺少完整測試報告（找不到 $REPORT），請先執行併回前完整測試" >&2; exit 1; }

WT_HEAD=$(git -C "$WT" rev-parse HEAD)
python3 - "$REPORT" "$WT_HEAD" <<'PY'
import re, sys
text = open(sys.argv[1], encoding="utf-8", errors="replace").read()
head = sys.argv[2]

if not re.search(r"結論[：:]\s*通過", text):
    print("報告未通過（未見「結論：通過」），中止併回", file=sys.stderr)
    sys.exit(1)

m = re.search(r"Commit[：:]\s*([0-9a-fA-F]{7,40})", text)
if not m or not head.startswith(m.group(1).lower()):
    got = m.group(1) if m else "無"
    print(f"報告 Commit（{got}）與 worktree HEAD（{head}）不一致，中止併回", file=sys.stderr)
    sys.exit(1)

suites = ["IdentityApi.Tests", "DeveloperApi.Tests", "AdminApi.Tests", "E2E.Tests", "npm run test:e2e"]
for s in suites:
    pat = re.compile(rf"{re.escape(s)}[^\n]*?(\d+)\s*失敗")
    sm = pat.search(text)
    if not sm:
        print(f"報告缺少五組測試之一或格式不符（缺少 {s} 的失敗數），中止併回", file=sys.stderr)
        sys.exit(1)
    if int(sm.group(1)) != 0:
        print(f"報告中 {s} 失敗數非 0（{sm.group(1)}），中止併回", file=sys.stderr)
        sys.exit(1)
PY

git -C "$ROOT" merge --ff-only "$BR"
git -C "$ROOT" merge-base --is-ancestor "$BR" main

mkdir -p "$ROOT/.scratch/reports/$N"
cp "$WT"/.scratch/*.md "$ROOT/.scratch/reports/$N/" 2>/dev/null || true

docker compose -p "auth-e2e-$N" -f "$WT/docker-compose.yml" down -v --rmi local
ORCA="${ORCA_CLI_COMMAND:-orca-ide}"
"$ORCA" worktree rm --worktree "name:$WT_NAME" --delete-branch --json </dev/null >/dev/null
[ ! -e "$WT" ] || { echo "worktree 移除後目錄仍存在：$WT" >&2; exit 1; }
if git -C "$ROOT" show-ref --verify --quiet "refs/heads/$BR"; then
  git -C "$ROOT" branch -d "$BR"
fi

gh issue close "$N" --repo yaochangyu/auth-platform --comment "已併回本機 main（尚未推送）。"
echo "#$N 完成"
