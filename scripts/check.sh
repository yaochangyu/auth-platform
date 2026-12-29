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

echo "== 程式碼審查標準檢查"
if [ ! -f CODING_STANDARDS.md ]; then
  failed+=("缺少 CODING_STANDARDS.md")
else
  node -e '
    const fs = require("fs");
    const path = require("path");
    const md = fs.readFileSync("CODING_STANDARDS.md", "utf8");
    const pkg = JSON.parse(fs.readFileSync("package.json", "utf8"));
    const errs = [];
    if (!md.trim() || !md.includes("yaochangyu/api.template")) {
      errs.push("CODING_STANDARDS.md 空白或缺少 yaochangyu/api.template 讀取指令");
    }
    const stdPath = path.resolve("CODING_STANDARDS.md");
    for (const doc of ["CLAUDE.md", "docs/agents/orca-ticket-flow.md"]) {
      const content = fs.readFileSync(doc, "utf8");
      if (!content.includes("CODING_STANDARDS.md")) {
        errs.push(`${doc} 未指引 CODING_STANDARDS.md`);
        continue;
      }
      const hasValidLink = [...content.matchAll(/\[[^\]]*\]\(([^)]+)\)/g)].some((m) => {
        const file = m[1].trim().split(/\s+/)[0].split("#")[0];
        return file && path.resolve(path.dirname(doc), file) === stdPath && fs.existsSync(stdPath);
      });
      if (!hasValidLink) errs.push(`${doc} 未以可用 Markdown 連結指引 CODING_STANDARDS.md`);
    }
    const mdBody = md.replace(/```[\s\S]*?```/g, "").replace(/`[^`\n]+`/g, "");
    for (const m of mdBody.matchAll(/\[[^\]]*\]\(([^)]+)\)/g)) {
      const raw = m[1].trim().split(/\s+/)[0];
      if (/^(https?:|mailto:|#)/i.test(raw)) continue;
      if (/#L\d+/i.test(raw)) errs.push(`禁止使用行號錨點：${raw}`);
      const file = raw.split("#")[0];
      if (file && !fs.existsSync(path.resolve(file))) errs.push(`斷裂連結：${raw}`);
    }
    for (const m of md.matchAll(/\b(scripts\/[A-Za-z0-9_./-]+\.sh)\b/g)) {
      if (!fs.existsSync(m[1])) errs.push(`缺少腳本：${m[1]}`);
    }
    for (const m of md.matchAll(/\bnpm run ([A-Za-z0-9:_-]+)\b/g)) {
      if (!pkg.scripts || !pkg.scripts[m[1]]) errs.push(`未知 npm script：${m[1]}`);
    }
    if (errs.length) { console.error(errs.join("\n")); process.exit(1); }
  ' || failed+=("CODING_STANDARDS.md 連結或本機指令檢查失敗")
fi

if [ ${#failed[@]} -gt 0 ]; then
  printf '檢查未通過：%s\n' "${failed[@]}" >&2
  exit 1
fi
echo "檢查通過"
