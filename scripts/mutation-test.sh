#!/usr/bin/env bash
# 只對「基準 commit 之後改到的後端程式行」做變異測試（Stryker.NET，版本固定於 .config/dotnet-tools.json）。
# 用法：scripts/mutation-test.sh <基準 commit>
# 環境變數（皆可省略）：
#   MUTATION_CONCURRENCY      平行測試工作數，預設 4
#   MUTATION_TIMEOUT          每個產品專案的逾時秒數，預設 7200
#   MUTATION_FILTER_IDENTITY  IdentityApi 的測試篩選（dotnet test --filter 語法）
#   MUTATION_FILTER_DEVELOPER、MUTATION_FILTER_ADMIN、MUTATION_FILTER_SHARED 同上
# 結束碼：0 執行完成（分數與存活清單由審查者判斷）；1 沒有跑完或結果不可採用；2 用法錯誤；
#         3 有改動無法用變異測試下結論（沒有可變異的行、只刪除程式、沒有測試專案），須人工驗收。
# 注意：Timeout 不代表已殺掉（主機負載高時會誤判），須照 docs/agents/orca-ticket-flow.md 第 7 節人工確認。
set -euo pipefail

[ $# -eq 1 ] || { echo "用法：$0 <基準 commit>" >&2; exit 2; }
ROOT=$(git rev-parse --show-toplevel)
cd "$ROOT"
BASE=$(git rev-parse --verify --quiet "$1^{commit}") || { echo "找不到基準 commit：$1" >&2; exit 2; }
for tool in jq node; do
  command -v "$tool" >/dev/null || { echo "需要 $tool" >&2; exit 2; }
done

# 印出檔案中「基準之後改到的行」的 Stryker 範圍 {起..迄}{起..迄}；只有刪除行時不印。
# Stryker 的單位是字元位置而不是行號：從 0 起算、以 UTF-16 計、不含 BOM，CRLF 算兩個字元。
spans() {
  git diff -U0 --no-color --no-ext-diff --no-renames "$BASE" -- ":(top,literal)$1" | node -e '
    const fs = require("node:fs")
    const offsets = [0]
    for (const line of fs.readFileSync(process.argv[1], "utf8").replace(/^\uFEFF/, "").split("\n")) {
      offsets.push(offsets.at(-1) + line.length + 1)
    }
    for (const [, start, count = "1"] of fs.readFileSync(0, "utf8").matchAll(/^@@ -\S+ \+(\d+)(?:,(\d+))? @@/gm)) {
      const first = Number(start) - 1
      if (count !== "0") process.stdout.write(`{${offsets[first]}..${offsets[first + Number(count)]}}`)
    }
  ' "$1"
}

# 基準對工作目錄比較（含未提交修改），另加尚未追蹤的新檔；刪除的檔案沒有東西可變異。
# 分開取清單再過濾：git 失敗時要中止，不能變成「沒有變更」。
files=$(
  git -c core.quotePath=false diff --name-only --no-renames --diff-filter=d "$BASE" -- apps
  git -c core.quotePath=false ls-files --others --exclude-standard -- apps
)
mapfile -t CHANGED < <(grep -E '\.cs$' <<<"$files" | sort -u || true)

# 產品專案目錄 | 專案檔 | 測試專案 | 篩選環境變數
TARGETS=(
  "apps/identity-api|IdentityApi.csproj|IdentityApi.Tests|MUTATION_FILTER_IDENTITY"
  "apps/developer-api|DeveloperApi.csproj|DeveloperApi.Tests|MUTATION_FILTER_DEVELOPER"
  "apps/admin-api|AdminApi.csproj|AdminApi.Tests|MUTATION_FILTER_ADMIN"
  "apps/demo-hub|DemoHub.csproj|DemoHub.Tests|MUTATION_FILTER_DEMOHUB"
  "apps/auth-shared|AuthShared.csproj|IdentityApi.Tests DeveloperApi.Tests AdminApi.Tests DemoHub.Tests|MUTATION_FILTER_SHARED"
)

inconclusive=0
for file in "${CHANGED[@]}"; do
  case $file in
    apps/identity-api/* | apps/developer-api/* | apps/admin-api/* | apps/demo-hub/* | apps/auth-shared/*) ;;
    *)
      echo "略過（沒有對應的測試專案，需人工驗收）：$file"
      inconclusive=1
      ;;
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
    span=
    if git cat-file -e "$BASE:$file" 2>/dev/null; then
      span=$(spans "$file")
      if [ -z "$span" ]; then
        echo "略過（只刪除程式，沒有新的行可變異，需人工驗收）：$file"
        inconclusive=1
        continue
      fi
    fi
    args+=(--mutate "**/${file#"$dir"/}$span")
  done
  [ ${#args[@]} -gt 0 ] || continue

  for test in $tests; do
    args+=(--test-project "$ROOT/tests/$test/$test.csproj")
  done
  filter=${!filter_var:-}
  if [[ " $tests " == *" IdentityApi.Tests "* ]]; then
    [ -n "$filter" ] || echo "警告：沒有設定 $filter_var，每次會跑完整的 IdentityApi.Tests（一次約 5 分鐘），可能逾時。" >&2
    # deployment 情境用固定的埠與網段起 compose，平行的測試行程會互撞，造成假的已殺掉。
    filter="${filter:+($filter)&}Category!=deployment"
  fi
  [ -z "$filter" ] || args+=(--test-case-filter "$filter")

  [ "$ran" -gt 0 ] || dotnet tool restore >/dev/null
  ran=$((ran + 1))
  name=${dir#apps/}
  echo "== $name：變異測試開始（報告在 $OUT/$name）"
  start=$SECONDS
  rc=0
  # --break-on-initial-test-failure：未變異就紅燈時直接停，避免每個變異都被當成「已殺掉」。
  (cd "$dir" && MUTATION_TESTING=1 timeout "${MUTATION_TIMEOUT:-7200}" dotnet stryker \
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

  # 改到的行沒有可變異的程式（例如只改宣告、註解）時，不能當成通過。
  if [ "$(jq '[.files[].mutants[] | select(.status != "Ignored" and .status != "CompileError")] | length' "$report")" -eq 0 ]; then
    echo "$name：改到的行沒有可測試的變異，沒有結論，需人工驗收。"
    inconclusive=1
    continue
  fi

  if jq -e '[.files[].mutants[] | select(.status | IN("Killed", "Survived", "Timeout")) | .coveredBy // [] | length] | length > 0 and add == 0' "$report" >/dev/null; then
    echo "警告：覆蓋率擷取失敗，每個變異都跑了全部測試；多半是當時環境不穩，請確認主機負載後重跑。" >&2
  fi

  jq -r '
    [.files[].mutants[]] as $all
    | ($all | group_by(.status) | map("\(.[0].status)=\(length)") | join(" ")),
      (.files | to_entries[] | .key as $f | .value.mutants[]
        | select(.status == "Survived" or .status == "NoCoverage" or .status == "Timeout")
        | "\(.status)\t\($f):\(.location.start.line)\t\(.mutatorName)\t\(.replacement // "" | gsub("\\s+"; " "))")
  ' "$report"
done

if [ "$ran" -eq 0 ] && [ "$inconclusive" -eq 0 ]; then
  echo "$1 之後沒有後端產品程式變更，不需要執行變異測試。"
fi
[ "$failed" -eq 0 ] || exit 1
[ "$inconclusive" -eq 0 ] || exit 3
