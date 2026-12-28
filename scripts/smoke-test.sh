#!/usr/bin/env bash
# 端到端煙霧測試：註冊 -> 啟用 -> 登入 -> 變更密碼 -> 忘記密碼重設 -> 授權撤銷
# 前置：docker compose up -d 已啟動（網域以 curl --resolve 模擬，不需要修改 /etc/hosts）
# 隔離環境用法：設定 E2E_COMPOSE_PROJECT 與六個 E2E_*_PORT。
# 注意：phase3-smoke-test.sh 會用完忘記密碼的限流額度，接在它後面執行時請間隔 1 分鐘。
set -euo pipefail

# docker compose 指令需要在專案根目錄執行。
SCRIPT_DIR=$(cd "$(dirname "${BASH_SOURCE[0]}")" && pwd)
cd "$SCRIPT_DIR/.."
source "$SCRIPT_DIR/lib-smoke-env.sh"

BASE="$MEMBER"
JAR=$(mktemp)
trap 'rm -f "$JAR"' EXIT

EMAIL="smoke-$(date +%s)@1111.com.tw"
PASSWORD="P@ssw0rd2026!"
NEW_PASSWORD="P@ssw0rd2027!"
# 重設密碼不可沿用目前或最近 3 次用過的密碼。
RESET_PASSWORD="P@ssw0rd2028!"

source "$SCRIPT_DIR/lib-mail.sh"
source "$SCRIPT_DIR/lib-smoke-common.sh"

# 本腳本的標題前不空行，覆寫共用版本。
step() { echo "== $1 =="; }

# 隔離環境：確認 HTTP 目標埠屬於指定的 compose 專案，避免在別的環境留下測試帳號。
if [ -n "${E2E_COMPOSE_PROJECT:-}" ]; then assert_compose_matches_http; fi

# 只印狀態碼，不印回應內容。
HTTP_LINE='  HTTP %{http_code}\n'

step "1. 申請註冊"
c -sf -o /dev/null -w "$HTTP_LINE" -c "$JAR" -X POST "$BASE/api/v1/auth/register" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\"}"

step "2. 取得信箱權杖並完成註冊"
TOKEN=$(wait_for_token "$EMAIL" "請驗證您的會員信箱")
c -sf -o /dev/null -w "$HTTP_LINE" -c "$JAR" -X POST "$BASE/api/v1/auth/register/complete" \
  -H "Content-Type: application/json" \
  -d "{\"verificationToken\":\"$TOKEN\",\"password\":\"$PASSWORD\",\"confirmPassword\":\"$PASSWORD\",\"displayName\":\"Smoke Test\"}"

step "3. 登入"
c -sf -o /dev/null -w "$HTTP_LINE" -c "$JAR" -b "$JAR" -X POST "$BASE/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\",\"password\":\"$PASSWORD\"}"

step "4. 取得個人檔案（驗證 Session Cookie 有效）"
c -sf -o /dev/null -w "$HTTP_LINE" -b "$JAR" "$BASE/api/v1/member/profile"

step "5. 變更密碼"
c -sf -o /dev/null -w "$HTTP_LINE" -c "$JAR" -b "$JAR" -X PUT "$BASE/api/v1/member/password" \
  -H "Content-Type: application/json" \
  -d "{\"currentPassword\":\"$PASSWORD\",\"newPassword\":\"$NEW_PASSWORD\",\"confirmPassword\":\"$NEW_PASSWORD\"}"
c -sf -o /dev/null -X POST "$BASE/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\",\"password\":\"$NEW_PASSWORD\"}" || fail "變更後的新密碼無法登入"

step "6. 忘記密碼"
c -sf -o /dev/null -w "$HTTP_LINE" -X POST "$BASE/api/v1/auth/forgot-password" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\"}"

RESET_TOKEN=$(wait_for_token "$EMAIL" "重設您的密碼")
step "7. 重設密碼"
c -sf -o /dev/null -w "$HTTP_LINE" -X POST "$BASE/api/v1/auth/reset-password" \
  -H "Content-Type: application/json" \
  -d "{\"verificationToken\":\"$RESET_TOKEN\",\"newPassword\":\"$RESET_PASSWORD\",\"confirmPassword\":\"$RESET_PASSWORD\"}"

step "8. 以重設後密碼重新登入"
c -sf -o /dev/null -w "$HTTP_LINE" -c "$JAR" -b "$JAR" -X POST "$BASE/api/v1/auth/login" \
  -H "Content-Type: application/json" \
  -d "{\"email\":\"$EMAIL\",\"password\":\"$RESET_PASSWORD\"}"

step "9. 查詢已連結應用程式清單（預期為空清單）"
APPS=$(c -sf -b "$JAR" "$BASE/api/v1/member/connected-apps")
case "$APPS" in *'"totalCount":0'*) echo "  已連結應用程式清單為空";; *) fail "已連結應用程式清單不是空的";; esac

step "全部流程通過"
