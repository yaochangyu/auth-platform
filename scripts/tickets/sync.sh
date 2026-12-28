#!/usr/bin/env bash
# 併入最新 main 到工單 worktree；只允許產出物衝突並自動重建提交，其餘衝突立即中止。
# 用法：scripts/tickets/sync.sh <單號> <worktree名稱>
set -euo pipefail

[ $# -eq 2 ] || { echo "用法：$0 <單號> <worktree名稱>" >&2; exit 2; }
N=$1; WT_NAME=$2

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
ROOT=$(git -C "$SCRIPT_DIR/../.." worktree list --porcelain | sed -n '1s/^worktree //p')
WT="$ROOT/$WT_NAME"
[ -d "$WT" ] || { echo "找不到 worktree：$WT" >&2; exit 1; }
[ -z "$(git -C "$WT" status --porcelain)" ] || {
  echo "worktree 工作目錄不乾淨，請先提交或清理後再同步：$WT" >&2
  exit 1
}

if ! git -C "$WT" merge --no-commit main >/dev/null 2>&1; then
  unmerged=$(git -C "$WT" diff --name-only --diff-filter=U)
  bad=$(grep -vxE 'docs/(auth-platform-spec-guide\.html|specs/auth-platform-all-v1\.yaml|diagrams/[^/]+\.svg)' <<<"$unmerged" || true)
  if [ -n "$bad" ]; then
    echo "CONFLICT: 發現非產出物檔案衝突，已中止合併（請手動解決）：$bad" >&2
    exit 1
  fi
  while IFS= read -r f; do
    [ -z "$f" ] || git -C "$WT" checkout --theirs -- "$f"
  done <<<"$unmerged"
fi

npm --prefix "$WT" run docs:build >/dev/null
git -C "$WT" add docs
[ -z "$(git -C "$WT" diff --name-only --diff-filter=U)" ] || { echo "仍有未解決的衝突" >&2; exit 1; }
if git -C "$WT" grep -nE '^(<<<<<<< |>>>>>>> )' -- . >/dev/null 2>&1; then
  echo "工作目錄仍殘留衝突標記" >&2
  exit 1
fi

if [ -f "$(git -C "$WT" rev-parse --git-path MERGE_HEAD)" ]; then
  git -C "$WT" commit -q -m "🔀 chore(git)(#$N): 合併 main" -m "Bundle: #$N"
fi

[ -z "$(git -C "$WT" status --porcelain)" ] || { echo "同步後 worktree 仍有未提交變更" >&2; exit 1; }
git -C "$WT" merge-base --is-ancestor main HEAD || { echo "main 尚未成為 HEAD 的祖先" >&2; exit 1; }
echo "#$N synced $(git -C "$WT" log -1 --format='%h %s')"
