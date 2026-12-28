#!/usr/bin/env bash
# oauth-smoke-test.sh 與 phase3-smoke-test.sh 共用的函式。
# 須先 source lib-smoke-env.sh、lib-mail.sh；呼叫端另須設定 PASSWORD 與 PASS=0。

source "$(dirname "${BASH_SOURCE[0]}")/lib-smoke-common.sh"

ok() { PASS=$((PASS + 1)); echo "  ✔ $1"; }
expect_nonempty() { [ -n "$2" ] && [ "$2" != "null" ] && ok "$1" || fail "$1：值為空"; }

# 覆寫 lib-smoke-common.sh 的 c()：這兩支腳本以 -sS 呼叫。
c() { curl -sS "${RESOLVE[@]}" "$@"; }
http_status() { c -o /dev/null -w '%{http_code}' "$@"; }
location_of() { grep -i '^location:' | sed 's/^[^:]*: *//; s/\r$//'; }
urlenc() { jq -rn --arg v "$1" '$v|@uri'; }
b64url() { openssl base64 -A | tr '+/' '-_' | tr -d '='; }
query_param() { printf '%s' "$1" | sed -n "s/.*[?&]$2=\([^&]*\).*/\1/p"; }

# 失敗訊息不可帶出授權碼、權杖或完整回應：網址只留路徑與 error，回應只留 error 欄位（非 JSON 時只留 curl 的錯誤列）。
safe_url() { local e; e=$(query_param "$1" error); printf '%s%s' "${1%%[?#]*}" "${e:+（error=$e）}"; }
error_of() { jq -r '.error // .title // "回應沒有 error 欄位"' <<<"$1" 2>/dev/null || grep '^curl:' <<<"$1" || echo "回應不是 JSON"; }

new_verifier() { openssl rand -base64 48 | tr '+/' '-_' | tr -d '=\n'; }
challenge_of() { printf %s "$1" | openssl dgst -sha256 -binary | b64url; }

register_and_login() { # email displayName jar
  c -f -o /dev/null -X POST "$MEMBER/api/v1/auth/register" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1\"}"
  local token; token=$(mail_token "$1" "請驗證您的會員信箱") || fail "找不到 $1 的驗證信"
  c -f -o /dev/null -X POST "$MEMBER/api/v1/auth/register/complete" -H 'Content-Type: application/json' \
    -d "{\"verificationToken\":\"$token\",\"password\":\"$PASSWORD\",\"confirmPassword\":\"$PASSWORD\",\"displayName\":\"$2\"}"
  c -f -o /dev/null -c "$3" -X POST "$MEMBER/api/v1/auth/login" -H 'Content-Type: application/json' \
    -d "{\"email\":\"$1\",\"password\":\"$PASSWORD\"}"
}

# 第一方 SPA（Public Client、免同意）以 PKCE 取得 Access Token：與瀏覽器相同，帶著 SSO Cookie 走授權端點。
first_party_token() { # jar clientId redirectUri scope
  local verifier challenge location code
  verifier=$(new_verifier); challenge=$(challenge_of "$verifier")
  location=$(c -o /dev/null -D - -b "$1" "$AUTH/connect/authorize?client_id=$2&response_type=code&redirect_uri=$(urlenc "$3")&scope=$(urlenc "$4")&state=s&code_challenge=$challenge&code_challenge_method=S256" | location_of)
  code=$(query_param "$location" code)
  [ -n "$code" ] || fail "$2 沒有取得授權碼（Location：$(safe_url "$location")）"
  c -f -X POST "$AUTH/connect/token" -d grant_type=authorization_code -d "code=$code" -d "client_id=$2" \
    -d "redirect_uri=$3" -d "code_verifier=$verifier" | jq -r .access_token
}

api_status() { # method url token [json]
  local method="$1" url="$2" token="$3"; shift 3
  if [ $# -gt 0 ]; then
    http_status -X "$method" "$url" -H "Authorization: Bearer $token" -H 'Content-Type: application/json' -d "$1"
  else
    http_status -X "$method" "$url" -H "Authorization: Bearer $token"
  fi
}
