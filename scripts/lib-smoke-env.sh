#!/usr/bin/env bash
# 端到端煙霧測試共用的環境變數解析、curl --resolve 設定與 compose/HTTP 一致性檢查。

if [ -n "${E2E_COMPOSE_PROJECT:-}" ]; then
  for _e2e_var in E2E_MEMBER_PORT E2E_AUTH_PORT E2E_DEVELOPER_PORT E2E_ADMIN_PORT E2E_MAILPIT_PORT E2E_SMSPIT_PORT; do
    if [ -z "${!_e2e_var:-}" ]; then
      echo "  ✘ 已設定 E2E_COMPOSE_PROJECT=$E2E_COMPOSE_PROJECT，但缺少 $_e2e_var；請設定全部六個 E2E_*_PORT 後再執行。" >&2
      exit 1
    fi
  done
  export COMPOSE_PROJECT_NAME="$E2E_COMPOSE_PROJECT"
  # 隔離環境只認 E2E_*：清掉外部殘留值，避免連到別的環境（README：跑 e2e 時不可設定 *_PORT）。
  unset MAILPIT_API_URL SMSPIT_API_URL MEMBER_PORT AUTH_PORT DEVELOPER_PORT ADMIN_PORT
fi

# 對外網址與 redirect_uri 必須依 compose 自身的 *_PORT 計算（e2e 只換主機埠，容器內設定仍用這組埠號）。
_COMPOSE_MEMBER_PORT="${MEMBER_PORT:-8080}"
_COMPOSE_AUTH_PORT="${AUTH_PORT:-8091}"
_COMPOSE_DEV_PORT="${DEVELOPER_PORT:-8092}"
_COMPOSE_ADMIN_PORT="${ADMIN_PORT:-8093}"

MEMBER_PUBLIC_URL="http://member.1111.com.tw:${_COMPOSE_MEMBER_PORT}"
AUTH_PUBLIC_URL="http://auth.1111.com.tw:${_COMPOSE_AUTH_PORT}"
MEMBER_REDIRECT_URI="http://member.1111.com.tw:${_COMPOSE_MEMBER_PORT}/oauth/callback"
DEV_REDIRECT_URI="http://developer.1111.com.tw:${_COMPOSE_DEV_PORT}/oauth/callback"
ADMIN_REDIRECT_URI="http://admin.1111.com.tw:${_COMPOSE_ADMIN_PORT}/oauth/callback"

export MAILPIT_API_URL="${MAILPIT_API_URL:-http://127.0.0.1:${E2E_MAILPIT_PORT:-${MAILPIT_PORT:-8025}}}"
export SMSPIT_API_URL="${SMSPIT_API_URL:-http://127.0.0.1:${E2E_SMSPIT_PORT:-${SMSPIT_PORT:-8026}}}"

MEMBER_PORT="${E2E_MEMBER_PORT:-$_COMPOSE_MEMBER_PORT}"
AUTH_PORT="${E2E_AUTH_PORT:-$_COMPOSE_AUTH_PORT}"
DEV_PORT="${E2E_DEVELOPER_PORT:-$_COMPOSE_DEV_PORT}"
ADMIN_PORT="${E2E_ADMIN_PORT:-$_COMPOSE_ADMIN_PORT}"

MEMBER="http://member.1111.com.tw:$MEMBER_PORT"
AUTH="http://auth.1111.com.tw:$AUTH_PORT"
DEV="http://developer.1111.com.tw:$DEV_PORT"
ADMIN="http://admin.1111.com.tw:$ADMIN_PORT"

RESOLVE=(
  --resolve "member.1111.com.tw:$MEMBER_PORT:127.0.0.1"
  --resolve "auth.1111.com.tw:$AUTH_PORT:127.0.0.1"
  --resolve "developer.1111.com.tw:$DEV_PORT:127.0.0.1"
  --resolve "admin.1111.com.tw:$ADMIN_PORT:127.0.0.1"
)

# 對資料庫執行指令前，確認 docker compose 專案與 HTTP 連的是同一個環境，避免誤改別的專案資料庫。
assert_compose_matches_http() {
  local actual_port
  actual_port=$(docker compose port member-web 80 2>/dev/null | head -n1 | sed 's/.*://')
  if [ -z "$actual_port" ] || [ "$actual_port" != "$MEMBER_PORT" ]; then
    echo "  ✘ docker compose 專案（${COMPOSE_PROJECT_NAME:-預設}）的 member-web 埠號為「${actual_port:-無}」，與 HTTP 目標埠 $MEMBER_PORT 不符，中止資料庫操作。" >&2
    exit 1
  fi
}
