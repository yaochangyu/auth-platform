#!/usr/bin/env bash
# 只對「基準 commit 之後改到的後端產品檔案」做變異測試（Stryker.NET，版本固定於 .config/dotnet-tools.json）。
# 用法：scripts/mutation-test.sh <基準 commit>
# 環境變數（皆可省略）：
#   MUTATION_CONCURRENCY      平行測試工作數，預設 4
#   MUTATION_TIMEOUT          每個產品專案的逾時秒數，預設 7200
#   MUTATION_FILTER_IDENTITY  IdentityApi 的測試篩選（dotnet test --filter 語法）
#   MUTATION_FILTER_DEVELOPER、MUTATION_FILTER_ADMIN、MUTATION_FILTER_SHARED 同上
# 結束碼：0 執行完成（分數與存活清單由審查者判斷）；非 0 代表沒有跑完，結果不可採用。
# 注意：Timeout 不代表已殺掉（主機負載高時會誤判），須照 docs/agents/orca-ticket-flow.md 第 7 節人工確認。
set -euo pipefail

[ $# -eq 1 ] || { echo "用法：$0 <基準 commit>" >&2; exit 2; }
ROOT=$(git rev-parse --show-toplevel)
cd "$ROOT"
BASE=$(git rev-parse --verify --quiet "$1^{commit}") || { echo "找不到基準 commit：$1" >&2; exit 2; }
command -v jq >/dev/null || { echo "需要 jq" >&2; exit 2; }

# 基準對工作目錄比較（含未提交修改），另加尚未追蹤的新檔；刪除的檔案沒有東西可變異。
mapfile -t CHANGED < <(
  {
    git -c core.quotePath=false diff --name-only --no-renames --diff-filter=d "$BASE" -- apps
    git -c core.quotePath=false ls-files --others --exclude-standard -- apps
  } | grep -E '\.cs$' | sort -u || true
)

# 產品專案目錄 | 專案檔 | 測試專案 | 篩選環境變數
TARGETS=(
  "apps/identity-api|IdentityApi.csproj|IdentityApi.Tests|MUTATION_FILTER_IDENTITY"
  "apps/developer-api|DeveloperApi.csproj|DeveloperApi.Tests|MUTATION_FILTER_DEVELOPER"
  "apps/admin-api|AdminApi.csproj|AdminApi.Tests|MUTATION_FILTER_ADMIN"
  "apps/auth-shared|AuthShared.csproj|IdentityApi.Tests DeveloperApi.Tests AdminApi.Tests|MUTATION_FILTER_SHARED"
)

for file in "${CHANGED[@]}"; do
  case $file in
    apps/identity-api/* | apps/developer-api/* | apps/admin-api/* | apps/auth-shared/*) ;;
    *) echo "略過（沒有對應的測試專案，需人工驗收）：$file" ;;
  esac
done

OUT=$ROOT/StrykerOutput/$(date +%Y%m%d-%H%M%S)
ran=0
failed=0

for target in "${TARGETS[@]}"; do
  IFS='|' read -r dir project tests filter_var <<<"$target"
  args=()
  for file in "${CHANGED[@]}"; do
    [[ $file == "$dir"/* ]] || continue
    if [[ $file == */Migrations/* ]]; then
      echo "略過（EF Core 產生的 Migration）：$file"
      continue
    fi
    args+=(--mutate "**/${file#"$dir"/}")
  done
  [ ${#args[@]} -gt 0 ] || continue

  for test in $tests; do
    args+=(--test-project "$ROOT/tests/$test/$test.csproj")
  done
  [ -z "${!filter_var:-}" ] || args+=(--test-case-filter "${!filter_var}")

  [ "$ran" -gt 0 ] || dotnet tool restore >/dev/null
  ran=$((ran + 1))
  name=${dir#apps/}
  echo "== $name：變異測試開始（報告在 $OUT/$name）"
  start=$SECONDS
  rc=0
  # --break-on-initial-test-failure：未變異就紅燈時直接停，避免每個變異都被當成「已殺掉」。
  (cd "$dir" && timeout "${MUTATION_TIMEOUT:-7200}" dotnet stryker \
    --config-file "$ROOT/scripts/stryker-config.json" \
    --project "$project" "${args[@]}" \
    --concurrency "${MUTATION_CONCURRENCY:-4}" \
    --break-on-initial-test-failure --skip-version-check \
    --reporter json --reporter html --reporter cleartext \
    --output "$OUT/$name") || rc=$?
  echo "== $name：結束碼 $rc，耗時 $((SECONDS - start)) 秒"

  report=$OUT/$name/reports/mutation-report.json
  if [ "$rc" -ne 0 ] || [ ! -f "$report" ]; then
    echo "$name 沒有跑完（結束碼 $rc；124 代表逾時）" >&2
    failed=1
    continue
  fi

  jq -r '
    [.files[].mutants[]] as $all
    | ($all | group_by(.status) | map("\(.[0].status)=\(length)") | join(" ")),
      (.files | to_entries[] | .key as $f | .value.mutants[]
        | select(.status == "Survived" or .status == "NoCoverage" or .status == "Timeout")
        | "\(.status)\t\($f):\(.location.start.line)\t\(.mutatorName)\t\(.replacement // "" | gsub("\\s+"; " "))")
  ' "$report"
done

if [ "$ran" -eq 0 ]; then
  echo "$1 之後沒有後端產品程式變更，不需要執行變異測試。"
fi
exit "$failed"
