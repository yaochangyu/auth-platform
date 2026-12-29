#!/usr/bin/env bash
# 驗證 `npm run check` 與 .githooks（#210）。全部在暫存 clone 內進行，不動本 repo 的 git 設定與 hooks。
# 用法：bash scripts/verify-checks.sh（需先在本目錄 npm ci）
set -uo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
export GIT_CONFIG_GLOBAL=/dev/null GIT_CONFIG_NOSYSTEM=1
unset GIT_DIR GIT_WORK_TREE GIT_INDEX_FILE
export GIT_AUTHOR_NAME=verify GIT_AUTHOR_EMAIL=verify@example.invalid
export GIT_COMMITTER_NAME=verify GIT_COMMITTER_EMAIL=verify@example.invalid

FAILED=0
PASSED=0
g() { git -C "$REPO" "$@"; }
report() { # <結果 0/1> <名稱> <輸出>
  if [ "$1" = 0 ]; then
    PASSED=$((PASSED + 1)); echo "PASS  $2"
  else
    FAILED=$((FAILED + 1)); echo "FAIL  $2"; printf '%s\n' "$3" | tail -n 5 | sed 's/^/      | /'
  fi
}
allow() { # <名稱> <指令...>
  local name=$1 out rc; shift
  out=$("$@" 2>&1); rc=$?
  report "$((rc != 0))" "$name" "rc=$rc $out"
}
block() { # <名稱> <輸出須符合的樣式> <指令...>：須失敗，且是因為指定原因
  local name=$1 pattern=$2 out rc; shift 2
  out=$("$@" 2>&1); rc=$?
  if [ "$rc" != 0 ] && grep -qE "$pattern" <<<"$out"; then rc=0; else out="rc=$rc $out"; rc=1; fi
  report "$rc" "$name" "$out"
}
reset_to() { # <分支>：丟掉上一個案例的殘留
  g merge --abort >/dev/null 2>&1
  g reset -q --hard && g clean -qfd && g checkout -q "$1"
}
change() { echo "$RANDOM $RANDOM" >>"$REPO/notes-$1.txt"; g add "notes-$1.txt"; }
commit() { g commit -q "$@"; }
empty_commit() { g commit -q --allow-empty "$@"; } # 只驗訊息：會建立空 commit，案例互不影響
check() { (cd "$REPO" && npm run check); }
type_error() { echo 'const broken: number = "x"' >"$1"; }
no_leftover() { test -z "$(find "$1" -maxdepth 1 -name 'tmp.*')"; } # mktemp 的暫存目錄有清掉

# 各段平行執行，先建一份基準 repo 供各段複製
REPO=$TMP/base
git clone -q "$ROOT" "$REPO" || exit 1
# 以目前工作目錄的內容（含尚未 commit 的檔案）作為測試基準
git -C "$ROOT" ls-files -co --exclude-standard -z | tar -C "$ROOT" --null -T - -cf - | tar -C "$REPO" -xf -
echo node_modules >>"$REPO/.git/info/exclude"
ln -s "$ROOT/node_modules" "$REPO/node_modules"
g checkout -q -B main
g add -A
g commit -q --allow-empty -m base
# 尚未包含 hook 的舊分支
g checkout -q -b 1-old-branch
g rm -rq --ignore-unmatch .githooks >/dev/null
g commit -q --allow-empty -m "移除 hook"
g checkout -q main
g config core.hooksPath .githooks
g branch 210-ticket
g branch yaochangyu/210-prefixed

check_source() {
  echo "== npm run check：型別與語法"
  mkdir "$SEG/tmpdir"
  TMPDIR=$SEG/tmpdir allow "乾淨的工作目錄通過" check
  allow "check 不留下暫存目錄" no_leftover "$SEG/tmpdir"
  allow "check 不改動工作目錄" test -z "$(g status --porcelain)"

  type_error "$REPO/e2e/zz-type-error.ts"
  block "check：型別錯誤" 'TS2322' check
  reset_to main

  printf 'if true; then\n' >"$REPO/scripts/zz-syntax.sh"
  block "check：腳本語法錯誤" 'zz-syntax\.sh' check
  reset_to main

  printf 'if true; then\n' >>"$REPO/.githooks/commit-msg"
  block "check：hook 語法錯誤" '語法錯誤：\.githooks/commit-msg' check
  reset_to main
}

check_docs() {
  echo "== npm run check：文件產出物"
  echo '<!-- 手改 -->' >>"$REPO/docs/diagrams/01-system-topology.svg"
  block "check：產出物被手改" '01-system-topology\.svg' check
  reset_to main

  echo '<svg/>' >"$REPO/docs/diagrams/zz-orphan.svg"
  block "check：沒有來源的孤兒產出物" 'zz-orphan\.svg' check
  reset_to main

  sed -i '0,/^  title: .*/s//&（已改）/' "$REPO/docs/specs/admin-api-v1.yaml"
  block "check：改了來源未重建" 'auth-platform-spec-guide\.html' check
  allow "check 失敗時也不改動產出物" g diff --quiet -- docs/auth-platform-spec-guide.html
  reset_to main

  echo ': : [' >>"$REPO/docs/specs/admin-api-v1.yaml"
  block "check：docs:build 失敗" 'docs:build 失敗' check
  reset_to main
}

check_coding_standards() {
  echo "== npm run check：程式碼審查標準"
  rm -f "$REPO/CODING_STANDARDS.md"
  block "check：缺少 CODING_STANDARDS.md" '缺少 CODING_STANDARDS\.md' check

  # 在暫存 repo 模擬完整的 CODING_STANDARDS.md 與指引，驗證各類錯誤都能被擋下
  echo "- 審查標準：[CODING_STANDARDS.md](CODING_STANDARDS.md)" >>"$REPO/CLAUDE.md"
  echo "- 審查標準：[CODING_STANDARDS.md](../../CODING_STANDARDS.md)" >>"$REPO/docs/agents/orca-ticket-flow.md"
  printf '# 程式審查標準\n\n- 流程：[orca-ticket-flow.md](docs/agents/orca-ticket-flow.md#7-變異測試)\n- 檢查：`npm run check`、`scripts/check.sh`、`[範例](docs/not-real.md)`\n\n```bash\ngh api repos/yaochangyu/api.template/contents/dotnet-project-template/CODING_STANDARDS.md?ref=main\n```\n\n```markdown\n[範例](docs/not-real.md)\n```\n' >"$REPO/CODING_STANDARDS.md"
  allow "check：完整 CODING_STANDARDS.md（含 code block 與 inline code 假連結）與指引通過" check

  : >"$REPO/CODING_STANDARDS.md"
  block "check：CODING_STANDARDS 空檔" '空白或缺少.*api\.template' check

  printf '# 程式審查標準\n\n- 壞連結：[missing](docs/no-such-file.md)\n' >"$REPO/CODING_STANDARDS.md"
  block "check：CODING_STANDARDS 斷裂連結" '斷裂連結' check

  printf '# 程式審查標準\n\n- 行號錨點：[orca](docs/agents/orca-ticket-flow.md#L76)\n' >"$REPO/CODING_STANDARDS.md"
  block "check：CODING_STANDARDS 禁止行號錨點" '禁止使用行號錨點' check

  printf '# 程式審查標準\n\n- 壞腳本：`scripts/no-such.sh`\n' >"$REPO/CODING_STANDARDS.md"
  block "check：CODING_STANDARDS 不存在的腳本" '缺少腳本' check

  printf '# 程式審查標準\n\n- 壞指令：`npm run no-such-script`\n' >"$REPO/CODING_STANDARDS.md"
  block "check：CODING_STANDARDS 不存在的 npm script" '未知 npm script' check

  printf '# 程式審查標準\n\ngh api repos/yaochangyu/api.template/contents/dotnet-project-template/CODING_STANDARDS.md?ref=main\n' >"$REPO/CODING_STANDARDS.md"
  sed -i '/CODING_STANDARDS\.md/d' "$REPO/CLAUDE.md"
  block "check：CLAUDE.md 未指引 CODING_STANDARDS.md" 'CLAUDE\.md 未指引' check

  echo "- 審查標準：CODING_STANDARDS.md" >>"$REPO/CLAUDE.md"
  block "check：CLAUDE.md 僅寫檔名非可用連結" 'CLAUDE\.md 未以可用 Markdown 連結指引' check

  sed -i '/CODING_STANDARDS\.md/d' "$REPO/CLAUDE.md"
  echo "- 審查標準：[CODING_STANDARDS.md](CODING_STANDARDS.md)" >>"$REPO/CLAUDE.md"
  sed -i '/CODING_STANDARDS\.md/d' "$REPO/docs/agents/orca-ticket-flow.md"
  block "check：orca-ticket-flow.md 未指引 CODING_STANDARDS.md" 'orca-ticket-flow\.md 未指引' check

  echo "- 審查標準：[CODING_STANDARDS.md](docs/CODING_STANDARDS.md)" >>"$REPO/docs/agents/orca-ticket-flow.md"
  block "check：orca-ticket-flow.md 指引連結失效" 'orca-ticket-flow\.md 未以可用 Markdown 連結指引' check
  reset_to main
}

pre_commit() {
  echo "== pre-commit"
  reset_to 210-ticket
  mkdir "$SEG/tmpdir"
  change ok
  TMPDIR=$SEG/tmpdir allow "正常 commit 通過" commit -m "ok" -m "Bundle: #210"
  allow "pre-commit 不留下暫存目錄" no_leftover "$SEG/tmpdir"

  type_error "$REPO/e2e/zz-type-error.ts"
  g add e2e/zz-type-error.ts
  block "型別錯誤被擋" 'TS2322' commit -m "type" -m "Bundle: #210"
  reset_to 210-ticket
  type_error "$REPO/e2e/zz-staged.ts"
  g add e2e/zz-staged.ts
  echo 'export const fixed = 1' >"$REPO/e2e/zz-staged.ts"
  block "已暫存錯誤、工作目錄已修好仍被擋" 'TS2322' commit -m "type" -m "Bundle: #210"
  reset_to 210-ticket

  change unstaged
  type_error "$REPO/e2e/zz-type-error.ts"
  allow "未暫存的錯誤不影響 commit" commit -m "ok" -m "Bundle: #210"
  reset_to 210-ticket

  printf 'if true; then\n' >"$REPO/scripts/zz-syntax.sh"
  g add scripts/zz-syntax.sh
  block "腳本語法錯誤被擋" 'zz-syntax\.sh' commit -m "syntax" -m "Bundle: #210"
  reset_to 210-ticket

  echo '<!-- 手改 -->' >>"$REPO/docs/diagrams/01-system-topology.svg"
  g add docs/diagrams/01-system-topology.svg
  block "產出物不同步被擋" '01-system-topology\.svg' commit -m "docs" -m "Bundle: #210"
  reset_to 210-ticket

  g rm -q --cached scripts/check.sh
  allow "index 沒有 check.sh 時略過檢查" commit -m "no check" -m "Bundle: #210"
}

commit_msg() {
  echo "== commit-msg"
  # 只驗訊息：只掛 commit-msg，不必每次跑完整 pre-commit
  mkdir "$SEG/hooks"
  cp "$REPO/.githooks/commit-msg" "$SEG/hooks/"
  g config core.hooksPath "$SEG/hooks"
  reset_to 210-ticket
  block "Co-authored-by 被擋" '[Cc]o-[Aa]uthored-[Bb]y' empty_commit -m "x" -m "Co-authored-by: a <a@example.invalid>" -m "Bundle: #210"
  block "大小寫不同的 Co-Authored-By 被擋" '[Cc]o-[Aa]uthored-[Bb]y' empty_commit -m "x" -m $'Co-Authored-By: a <a@example.invalid>\nBundle: #210'
  allow "內文中段提到 Co-authored-by: 可通過" empty_commit -m "x" -m "內文提到 Co-authored-by: 標頭" -m "Bundle: #210"
  allow "行首提到 Co-authored-by 但沒有冒號可通過" empty_commit -m "x" -m "Co-authored-by 一律擋" -m "Bundle: #210"
  block "缺 Bundle 被擋" 'Bundle: #210' empty_commit -m "x"
  block "Bundle 不是最後一行被擋" 'Bundle: #210' empty_commit -m "x" -m "Bundle: #210" -m "後記"
  block "Bundle 單號與分支不符被擋" 'Bundle: #210' empty_commit -m "x" -m "Bundle: #21"
  allow "Bundle 後有空行與註解仍通過" empty_commit --cleanup=strip -m "x" -m $'Bundle: #210\n\n# 註解'
  change verbose
  GIT_EDITOR='sed -i "1i ok\n\nBundle: #210"' allow "commit -v 附的 diff 不算訊息" commit -v
  reset_to yaochangyu/210-prefixed
  block "帶前綴的工單分支缺 Bundle 被擋" 'Bundle: #210' empty_commit -m "x"

  reset_to main
  block "main 上的 Co-authored-by 被擋" '[Cc]o-[Aa]uthored-[Bb]y' empty_commit -m "x" -m "Co-authored-by: a <a@example.invalid>"
  allow "main 上的一般 commit 不需 Bundle" empty_commit -m "chore: 一般 commit"
  g checkout -q -b fix-10-x
  allow "單號不在開頭的分支不需 Bundle" empty_commit -m "x"
  g checkout -q --detach main
  allow "detached HEAD 的一般 commit 通過" empty_commit -m "x"

  echo "== rebase 期間"
  reset_to main
  echo main >"$REPO/conflict.txt"; g add conflict.txt; commit -m "main side"
  local backend
  for backend in merge apply; do
    g checkout -q -b "88-rebase-$backend" main~1
    echo ticket >"$REPO/conflict.txt"; g add conflict.txt; commit -m "ticket side" -m "Bundle: #88"
    g rebase -q "--$backend" main >/dev/null 2>&1
    echo both >"$REPO/conflict.txt"; g add conflict.txt
    block "rebase（$backend）衝突中缺 Bundle 被擋" 'Bundle: #88' commit -m "x"
    allow "rebase（$backend）衝突中帶 Bundle 通過" commit -m "x" -m "Bundle: #88"
    g rebase --abort
    reset_to main
  done
}

merging() {
  echo "== 合併"
  # main 先前進，210-ticket 併入 main 才會產生合併 commit
  empty_commit --no-verify -m "main 前進"
  reset_to 210-ticket
  block "合併 commit 的 Co-authored-by 被擋" '[Cc]o-[Aa]uthored-[Bb]y' g merge -q --no-ff main -m "merge" -m "Co-authored-by: a <a@example.invalid>"
  reset_to 210-ticket
  allow "自動合併 commit 不需 Bundle" g merge -q --no-ff main -m "Merge main"
  allow "確實產生合併 commit" g rev-parse -q --verify 'HEAD^2'

  reset_to main
  echo main >"$REPO/conflict.txt"; g add conflict.txt; commit -m "main side"
  reset_to 210-ticket
  echo ticket >"$REPO/conflict.txt"; g add conflict.txt; commit -m "ticket side" -m "Bundle: #210"
  g merge main >/dev/null 2>&1
  echo both >"$REPO/conflict.txt"; g add conflict.txt
  allow "解衝突後的合併 commit 不需 Bundle" commit --no-edit
}

old_and_worktree() {
  echo "== 舊分支與 worktree"
  reset_to 1-old-branch
  change old
  allow "尚未包含 hook 的舊分支可照常 commit" commit -m "old"
  reset_to main

  g worktree add -q "$SEG/wt" -b 77-in-worktree main
  ln -s "$ROOT/node_modules" "$SEG/wt/node_modules"
  echo x >"$SEG/wt/w.txt"; git -C "$SEG/wt" add w.txt
  block "worktree 內缺 Bundle 被擋" 'Bundle: #77' git -C "$SEG/wt" commit -q -m "x"
  type_error "$SEG/wt/e2e/zz-type-error.ts"
  git -C "$SEG/wt" add e2e/zz-type-error.ts
  block "worktree 內型別錯誤被擋" 'TS2322' git -C "$SEG/wt" commit -q -m "x" -m "Bundle: #77"
  git -C "$SEG/wt" reset -q --hard main
  echo ok >"$SEG/wt/w.txt"; git -C "$SEG/wt" add w.txt
  allow "worktree 內正常 commit 通過" git -C "$SEG/wt" commit -q -m "x" -m "Bundle: #77"
  rm "$SEG/wt/node_modules"
  echo y >>"$SEG/wt/w.txt"; git -C "$SEG/wt" add w.txt
  block "缺 node_modules 時擋下並提示 npm ci" 'npm ci' git -C "$SEG/wt" commit -q -m "x" -m "Bundle: #77"
}

segments=(check_source check_docs check_coding_standards pre_commit commit_msg merging old_and_worktree)
pids=()
for name in "${segments[@]}"; do
  (
    SEG=$TMP/$name
    REPO=$SEG/repo
    mkdir "$SEG" && cp -a "$TMP/base" "$REPO" || exit 1
    "$name"
    [ "$FAILED" = 0 ]
  ) >"$TMP/$name.log" 2>&1 &
  pids+=($!)
done

status=0
for i in "${!segments[@]}"; do
  wait "${pids[$i]}" || status=1
  cat "$TMP/${segments[$i]}.log"
done

echo
echo "通過 $(cat "$TMP"/*.log | grep -c '^PASS ')，失敗 $(cat "$TMP"/*.log | grep -c '^FAIL ')"
exit "$status"
