#!/usr/bin/env bash
# 主機時鐘檢查：完整測試開始時記錄、結束時比對牆鐘與 /proc/uptime 經過時間，差 > 2 秒標明警告但不中止。
# 用法：scripts/tickets/clock-check.sh <start|check> <狀態檔>
set -euo pipefail

[ $# -eq 2 ] || { echo "用法：$0 <start|check> <狀態檔>" >&2; exit 2; }
action=$1
state_file=$2

wall_cmd=${TICKET_WALL_CMD:-"date +%s.%N"}
uptime_cmd=${TICKET_UPTIME_CMD:-"awk '{print \$1}' /proc/uptime"}

read_clocks() {
  local w u
  w=$(eval "$wall_cmd")
  u=$(eval "$uptime_cmd")
  printf '%s %s\n' "$w" "$u"
}

case "$action" in
  start)
    mkdir -p "$(dirname "$state_file")"
    read_clocks >"$state_file"
    ;;
  check)
    [ -f "$state_file" ] || { echo "找不到時鐘狀態檔：$state_file（請先執行 start）" >&2; exit 2; }
    read -r w1 u1 <"$state_file"
    read -r w2 u2 <<<"$(read_clocks)"
    awk -v w1="$w1" -v u1="$u1" -v w2="$w2" -v u2="$u2" 'BEGIN {
      dw = w2 - w1
      du = u2 - u1
      diff = dw - du
      abs_diff = diff < 0 ? -diff : diff
      if (abs_diff > 2.0) {
        printf "WARNING: 主機時鐘偏移（牆鐘變化 %.3fs，uptime 變化 %.3fs，差距 %.3fs > 2s）\n", dw, du, diff
      }
    }'
    ;;
  *)
    echo "用法：$0 <start|check> <狀態檔>（不認識的動作：$action）" >&2
    exit 2
    ;;
esac
