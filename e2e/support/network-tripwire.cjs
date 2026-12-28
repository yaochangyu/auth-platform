// 由 isolation-guard.spec.ts 以 NODE_OPTIONS=--require 注入子行程（含 Playwright worker）：
// 記錄並阻擋所有 TCP 連出與 docker 指令，使「沒有送出任何請求」可驗證，紅燈狀態下也碰不到主環境。
const net = require('node:net')
const childProcess = require('node:child_process')
const { appendFileSync } = require('node:fs')

const block = (what) => {
  appendFileSync(process.env.E2E_GUARD_NETLOG, `${what}\n`)
  throw new Error(`network-tripwire 阻擋：${what}`)
}

const connect = net.Socket.prototype.connect
net.Socket.prototype.connect = function (...args) {
  const first = Array.isArray(args[0]) ? args[0][0] : args[0]
  const isPipe = typeof first === 'string' ? Number.isNaN(Number(first)) : Boolean(first?.path)
  if (!isPipe) {
    const target = typeof first === 'object' ? `${first.host ?? 'localhost'}:${first.port}` : `${args[1] ?? 'localhost'}:${first}`
    block(`connect ${target}`)
  }
  return connect.apply(this, args)
}

for (const name of ['spawn', 'spawnSync', 'exec', 'execSync', 'execFile', 'execFileSync']) {
  const original = childProcess[name]
  childProcess[name] = function (command, ...rest) {
    if (/^(\S*\/)?docker(\s|$)/.test(String(command))) block(`${name} docker`)
    return original.call(this, command, ...rest)
  }
}
