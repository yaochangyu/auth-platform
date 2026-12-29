#!/usr/bin/env bash
# 併回本機 main、清除容器與 worktree、關閉工單（絕不執行 git push）。
# 用法：scripts/tickets/finish.sh <單號> <worktree名稱>
set -euo pipefail

[ $# -eq 2 ] || { echo "用法：$0 <單號> <worktree名稱>" >&2; exit 2; }
N=$1; WT_NAME=$2

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
ROOT=$(git -C "$SCRIPT_DIR/../.." worktree list --porcelain | sed -n '1s/^worktree //p')
WT="$ROOT/$WT_NAME"
[ -d "$WT" ] || {
  echo "找不到 worktree：$WT（若 worktree 已移除只差關單，請執行：gh issue close $N --repo yaochangyu/auth-platform --comment \"已併回本機 main（尚未推送）。\"）" >&2
  exit 1
}

BR=$(git -C "$WT" branch --show-current)
[ -n "$BR" ] && [ "$BR" != "main" ] || { echo "worktree 分支無效（$BR），中止併回" >&2; exit 1; }
[ "$(git -C "$ROOT" branch --show-current)" = "main" ] || { echo "主目錄不在 main 分支，請先切換到 main" >&2; exit 1; }
[ -z "$(git -C "$WT" status --porcelain)" ] || { echo "worktree 工作目錄不乾淨（有未提交或未追蹤檔案），請先處理：$WT" >&2; exit 1; }
[ -z "$(git -C "$ROOT" status --porcelain --untracked-files=no)" ] || { echo "主目錄（main）有已追蹤檔案未提交，請先清理後再併回" >&2; exit 1; }

REPORT="$WT/.scratch/merge.md"
[ -f "$REPORT" ] || { echo "缺少完整測試報告（找不到 $REPORT），請先執行併回前完整測試" >&2; exit 1; }

WT_HEAD=$(git -C "$WT" rev-parse HEAD)
python3 - "$REPORT" "$WT_HEAD" <<'PY'
import re, sys
text = open(sys.argv[1], encoding="utf-8", errors="replace").read()
head = sys.argv[2]

head_block = "\n".join(text.splitlines()[:10])
cm = re.search(r"^\s*結論[：:]\s*(.+?)\s*$", head_block, re.MULTILINE)
if not cm or cm.group(1) != "通過":
    got = cm.group(1) if cm else "無"
    print(f"報告未通過（摘要結論為「{got}」，須為整行「結論：通過」），中止併回", file=sys.stderr)
    sys.exit(1)

m = re.search(r"Commit[：:]\s*([0-9a-fA-F]{7,40})", text)
if not m or not head.startswith(m.group(1).lower()):
    got = m.group(1) if m else "無"
    print(f"報告 Commit（{got}）與 worktree HEAD（{head}）不一致，中止併回", file=sys.stderr)
    sys.exit(1)

suites = ["IdentityApi.Tests", "DeveloperApi.Tests", "AdminApi.Tests", "DemoHub.Tests", "E2E.Tests", "npm run test:e2e"]
for s in suites:
    pat = re.compile(rf"{re.escape(s)}[^\n]*?(\d+)\s*失敗")
    sm = pat.search(text)
    if not sm:
        print(f"報告缺少六組測試之一或格式不符（缺少 {s} 的失敗數），中止併回", file=sys.stderr)
        sys.exit(1)
    if int(sm.group(1)) != 0:
        print(f"報告中 {s} 失敗數非 0（{sm.group(1)}），中止併回", file=sys.stderr)
        sys.exit(1)
PY

if git -C "$ROOT" merge-base --is-ancestor "$BR" main; then
  echo "分支 $BR 已在 main 內，略過合併直接續跑清除與關單" >&2
else
  git -C "$ROOT" merge-base --is-ancestor main "$BR" || {
    echo "main 已前進（main 非 $BR 的祖先），請先執行 sync.sh 並重跑完整測試" >&2
    exit 1
  }
  # 併回前核對情境確實有執行，不靠自報；用 worktree 內的腳本（主目錄那支只會比對 main 自己）
  (. "$WT/.scratch/env.sh" &&
    "$WT/scripts/tickets/check-scenarios.sh" main "$WT/.scratch/trx" "$WT/test-results/results.json") || {
    echo "情境執行核對未通過，中止併回" >&2
    exit 1
  }
  git -C "$ROOT" merge --ff-only "$BR"
  git -C "$ROOT" merge-base --is-ancestor "$BR" main
fi

mkdir -p "$ROOT/.scratch/reports/$N"
shopt -s nullglob
md_files=("$WT"/.scratch/*.md)
shopt -u nullglob
[ "${#md_files[@]}" -gt 0 ] || { echo "找不到可備份的回報檔：$WT/.scratch/*.md" >&2; exit 1; }
cp "${md_files[@]}" "$ROOT/.scratch/reports/$N/"

docker compose -p "auth-e2e-$N" -f "$WT/docker-compose.yml" down -v --rmi local
ORCA="${ORCA_CLI_COMMAND:-orca-ide}"
"$ORCA" worktree rm --worktree "name:$WT_NAME" --delete-branch --json </dev/null >/dev/null
[ ! -e "$WT" ] || { echo "worktree 移除後目錄仍存在：$WT" >&2; exit 1; }
if git -C "$ROOT" show-ref --verify --quiet "refs/heads/$BR"; then
  git -C "$ROOT" branch -d "$BR"
fi

gh issue close "$N" --repo yaochangyu/auth-platform --comment "已併回本機 main（尚未推送）。"
echo "#$N 完成"