#!/usr/bin/env bash
# `npm run check` 的本體：e2e 型別檢查、腳本語法檢查、文件產出物與來源同步。全部跑完才回報，不改動工作目錄。
set -uo pipefail
cd "$(dirname "$0")/.." || exit 1

tmp=$(mktemp -d) || exit 1
trap 'rm -rf "$tmp"' EXIT
failed=()

echo "== e2e 型別檢查"
npx --no-install tsc -p tsconfig.e2e.json --noEmit || failed+=("e2e 型別檢查")

echo "== 腳本語法檢查"
for f in scripts/*.sh scripts/tickets/*.sh .githooks/*; do
  bash -n "$f" || failed+=("語法錯誤：$f")
done

echo "== 文件產出物同步檢查"
# 在副本內重建再比對，避免改到工作目錄；先刪掉副本內的產出物，沒有來源的舊檔才比得出來
if cp -R docs scripts package.json "$tmp/" && ln -s "$PWD/node_modules" "$tmp/node_modules" &&
  rm -f "$tmp"/docs/diagrams/*.svg "$tmp/docs/specs/auth-platform-all-v1.yaml" "$tmp/docs/auth-platform-spec-guide.html" &&
  (cd "$tmp" && npm run docs:build >build.log 2>&1 || { cat build.log; exit 1; }); then
  diff -rq docs "$tmp/docs" || failed+=("文件產出物與來源不同步：執行 npm run docs:build 後一併提交")
else
  failed+=("docs:build 失敗")
fi

if [ ${#failed[@]} -gt 0 ]; then
  printf '檢查未通過：%s\n' "${failed[@]}" >&2
  exit 1
fi
echo "檢查通過"
