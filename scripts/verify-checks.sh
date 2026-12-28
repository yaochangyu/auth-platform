#!/usr/bin/env bash
# 驗證 `npm run check` 與 .githooks（#210）。全部在暫存 clone 內進行，不動本 repo 的 git 設定與 hooks。
# 用法：bash scripts/verify-checks.sh（需先在本目錄 npm ci）
set -uo pipefail

ROOT=$(cd "$(dirname "$0")/.." && pwd)
TMP=$(mktemp -d)
trap 'rm -rf "$TMP"' EXIT
REPO=$TMP/repo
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
msg() { g commit -q --allow-empty "$@"; } # 只驗訊息：空 commit，案例互不影響
check() { (cd "$REPO" && npm run check); }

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

echo "== npm run check"
allow "乾淨的工作目錄通過" check
allow "check 不改動工作目錄" test -z "$(g status --porcelain)"

echo 'const broken: number = "x"' >"$REPO/e2e/zz-type-error.ts"
block "check：型別錯誤" 'TS2322' check
reset_to main

printf 'if true; then\n' >"$REPO/scripts/zz-syntax.sh"
block "check：腳本語法錯誤" 'zz-syntax\.sh' check
reset_to main

echo '<!-- 手改 -->' >>"$REPO/docs/diagrams/01-system-topology.svg"
block "check：產出物被手改" '01-system-topology\.svg' check
reset_to main

sed -i '0,/^  title: .*/s//&（已改）/' "$REPO/docs/specs/admin-api-v1.yaml"
block "check：改了來源未重建" 'auth-platform-all-v1\.yaml' check
allow "check 失敗時也不改動產出物" g diff --quiet -- docs/specs/auth-platform-all-v1.yaml
reset_to main

echo "== pre-commit"
reset_to 210-ticket
change ok
allow "正常 commit 通過" commit -m "ok" -m "Bundle: #210"

echo 'const broken: number = "x"' >"$REPO/e2e/zz-type-error.ts"
g add e2e/zz-type-error.ts
block "型別錯誤被擋" 'TS2322' commit -m "type" -m "Bundle: #210"
reset_to 210-ticket
echo 'const broken: number = "x"' >"$REPO/e2e/zz-type-error.ts"
g add e2e/zz-type-error.ts
echo 'export const fixed = 1' >"$REPO/e2e/zz-type-error.ts"
block "已暫存錯誤、工作目錄已修好仍被擋" 'TS2322' commit -m "type" -m "Bundle: #210"
reset_to 210-ticket

change unstaged
echo 'const broken: number = "x"' >"$REPO/e2e/zz-type-error.ts"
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

echo "== commit-msg"
block "Co-authored-by 被擋" '[Cc]o-[Aa]uthored-[Bb]y' msg -m "x" -m "Co-authored-by: a <a@example.invalid>" -m "Bundle: #210"
block "大小寫不同的 Co-Authored-By 被擋" '[Cc]o-[Aa]uthored-[Bb]y' msg -m "x" -m $'Co-Authored-By: a <a@example.invalid>\nBundle: #210'
block "缺 Bundle 被擋" 'Bundle: #210' msg -m "x"
block "Bundle 不是最後一行被擋" 'Bundle: #210' msg -m "x" -m "Bundle: #210" -m "後記"
block "Bundle 單號與分支不符被擋" 'Bundle: #210' msg -m "x" -m "Bundle: #21"
allow "Bundle 後有空行與註解仍通過" msg --cleanup=strip -m "x" -m $'Bundle: #210\n\n# 註解'
reset_to yaochangyu/210-prefixed
block "帶前綴的工單分支缺 Bundle 被擋" 'Bundle: #210' msg -m "x"

reset_to main
block "main 上的 Co-authored-by 被擋" '[Cc]o-[Aa]uthored-[Bb]y' msg -m "x" -m "Co-authored-by: a <a@example.invalid>"
allow "main 上的一般 commit 不需 Bundle" msg -m "chore: 一般 commit"

echo "== 合併"
# main 已前進，210-ticket 併入 main 會產生合併 commit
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

echo "== 舊分支與 worktree"
reset_to 1-old-branch
change old
allow "尚未包含 hook 的舊分支可照常 commit" commit -m "old"
reset_to main

g worktree add -q "$TMP/wt" -b 77-in-worktree main
ln -s "$ROOT/node_modules" "$TMP/wt/node_modules"
echo x >"$TMP/wt/w.txt"; git -C "$TMP/wt" add w.txt
block "worktree 內缺 Bundle 被擋" 'Bundle: #77' git -C "$TMP/wt" commit -q -m "x"
echo 'const broken: number = "x"' >"$TMP/wt/e2e/zz-type-error.ts"
git -C "$TMP/wt" add e2e/zz-type-error.ts
block "worktree 內型別錯誤被擋" 'TS2322' git -C "$TMP/wt" commit -q -m "x" -m "Bundle: #77"
git -C "$TMP/wt" reset -q --hard main
echo ok >"$TMP/wt/w.txt"; git -C "$TMP/wt" add w.txt
allow "worktree 內正常 commit 通過" git -C "$TMP/wt" commit -q -m "x" -m "Bundle: #77"
rm "$TMP/wt/node_modules"
echo y >>"$TMP/wt/w.txt"; git -C "$TMP/wt" add w.txt
block "缺 node_modules 時擋下並提示 npm ci" 'npm ci' git -C "$TMP/wt" commit -q -m "x" -m "Bundle: #77"

echo
echo "通過 $PASSED，失敗 $FAILED"
[ "$FAILED" = 0 ]
