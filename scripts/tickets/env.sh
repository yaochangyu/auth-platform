#!/usr/bin/env bash
# 計算單號對應的隔離環境變數（唯一來源）。
# 用法：eval "$(scripts/tickets/env.sh <單號>)"
set -euo pipefail

[ $# -eq 1 ] && [[ "$1" =~ ^[0-9]+$ ]] && [ "$1" -gt 0 ] || {
  echo "用法：$0 <正整數單號>" >&2
  exit 2
}

N=$1
S=$((N % 128 + 128))

cat <<EOF
export E2E_COMPOSE_PROJECT=auth-e2e-$N
export AUTH_NET_PREFIX=10.201.$S
export E2E_MEMBER_PORT=${S}00
export E2E_AUTH_PORT=${S}01
export E2E_DEVELOPER_PORT=${S}02
export E2E_ADMIN_PORT=${S}03
export E2E_MAILPIT_PORT=${S}04
export E2E_SMSPIT_PORT=${S}05
export E2E_DEMO_HUB_PORT=${S}06
export E2E_MOCK_OIDC_PORT=${S}07
export LDAP_TEST_NET_PREFIX_1=10.202.$S
export LDAP_TEST_NET_PREFIX_2=10.203.$S
export LDAP_TEST_PORT_BASE=${S}10
EOF
