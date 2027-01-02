import { spawnSync } from 'node:child_process'

const args = process.argv.slice(2)
const pw = spawnSync(
  'npx',
  ['--no-install', 'playwright', 'test', '--config=playwright.record.config.ts', ...args],
  { stdio: 'inherit' },
)

const idx = spawnSync('node', ['scripts/build-scenario-index.mjs'], { stdio: 'inherit' })
if (idx.status !== 0) process.exit(idx.status ?? 1)
process.exit(pw.status ?? 1)
