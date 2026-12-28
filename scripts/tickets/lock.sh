#!/usr/bin/env bash
# 跨 worktree 的 Docker／測試排隊鎖（單一鎖檔、shared／exclusive 雙模式）。
# 用法：scripts/tickets/lock.sh <shared|exclusive> -- <指令...>
set -euo pipefail

mode=${1:-}
case "$mode" in
  shared) flock_flag="-s" ;;
  exclusive) flock_flag="-x" ;;
  *)
    echo "用法：$0 <shared|exclusive> -- <指令...>（不認識的模式：$mode）" >&2
    exit 2
    ;;
esac
shift
[ "${1:-}" = "--" ] && [ $# -ge 2 ] || {
  echo "用法：$0 <shared|exclusive> -- <指令...>（缺少 -- 或指令）" >&2
  exit 2
}
shift

SCRIPT_DIR=$(cd "$(dirname "$0")" && pwd)
timeout=${TICKET_LOCK_TIMEOUT:-3600}
lock_file=${TICKET_LOCK_FILE:-"$(git -C "$SCRIPT_DIR/../.." rev-parse --path-format=absolute --git-common-dir)/tickets-docker.lock"}
mkdir -p "$(dirname "$lock_file")"

# 關閉常駐編譯行程，避免 MSBuild/VBCSCompiler 繼承 FD 9 導致指令結束後仍佔住鎖。
export MSBUILDDISABLENODEREUSE=1 DOTNET_CLI_USE_MSBUILD_SERVER=0 UseSharedCompilation=false

# 使用 FD 9（無 FD_CLOEXEC），確保子行程繼承鎖定；只殺包裝腳本時只要子行程仍在跑，鎖不會釋放。
exec 9>"$lock_file"
if ! flock "$flock_flag" -w "$timeout" 9; then
  echo "排隊鎖等待逾時（${timeout} 秒，模式：$mode，鎖檔：$lock_file）；請確認是否有其他工單執行中或殘留行程。" >&2
  exit 1
fi

"$@"
