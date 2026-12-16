#!/usr/bin/env node
// 由 docs/architecture/archify/*.json（唯一來源）呼叫 archify 產出互動 HTML 至 docs/diagrams-interactive/。
// archify 位置：環境變數 ARCHIFY_DIR，預設 ~/.claude/skills/archify。
import fs from 'node:fs';
import os from 'node:os';
import path from 'node:path';
import { spawnSync } from 'node:child_process';
import { fileURLToPath } from 'node:url';

const ROOT = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..');
const SRC_DIR = path.join(ROOT, 'docs', 'architecture', 'archify');
const ARCHIFY = path.join(process.env.ARCHIFY_DIR || path.join(os.homedir(), '.claude', 'skills', 'archify'), 'bin', 'archify.mjs');

if (!fs.existsSync(ARCHIFY)) {
  console.error(`找不到 archify：${ARCHIFY}（可用 ARCHIFY_DIR 指定）`);
  process.exit(1);
}

// archify 的瀏覽器檢查需要 Chrome/Chromium；未指定時改用 Playwright 已下載的 Chromium。
if (!process.env.ARCHIFY_CHROME) {
  const base = path.join(os.homedir(), '.cache', 'ms-playwright');
  const dirs = fs.existsSync(base) ? fs.readdirSync(base).filter((d) => /^chromium-\d+$/.test(d)).sort().reverse() : [];
  for (const d of dirs) {
    const exe = path.join(base, d, 'chrome-linux64', 'chrome');
    if (fs.existsSync(exe)) { process.env.ARCHIFY_CHROME = exe; break; }
  }
}

let failed = 0;
for (const file of fs.readdirSync(SRC_DIR).filter((f) => f.endsWith('.json')).sort()) {
  const src = path.join(SRC_DIR, file);
  const spec = JSON.parse(fs.readFileSync(src, 'utf8'));
  const out = path.join(ROOT, spec.meta.output);
  fs.mkdirSync(path.dirname(out), { recursive: true });
  const res = spawnSync(
    process.execPath,
    [ARCHIFY, 'finalize', spec.diagram_type, src, out, '--quality', spec.meta.quality_profile || 'showcase', '--no-update-notice'],
    { cwd: ROOT, encoding: 'utf8' },
  );
  const ok = res.status === 0;
  if (!ok) failed += 1;
  console.log(`${ok ? 'OK  ' : 'FAIL'} ${file} -> ${spec.meta.output}`);
  if (!ok) console.log((res.stdout + res.stderr).split('\n').slice(-15).join('\n'));
}
process.exit(failed ? 1 : 0);
