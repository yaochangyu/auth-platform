import { existsSync, mkdirSync, readFileSync, writeFileSync } from 'node:fs'
import { join, resolve } from 'node:path'

const SCENARIOS = [
  {
    id: 'S1',
    file: '01-member-lifecycle.webm',
    title: '會員註冊、資料管理與雙軌登入',
    roles: '會員',
    summary: 'Email 註冊 → Mailpit 驗證啟用 → 登入會員中心 → 補填個人資料（Write-Once 生日）→ SMSpit 6 碼 OTP 綁定手機 → 手機號碼雙軌登入',
  },
  {
    id: 'S2',
    file: '02-developer-admin-sso-consent.webm',
    title: '開發者申請應用、管理員審核上架與 DemoHub 第三方 SSO／授權同意全流程',
    roles: '開發者 → 管理員 → 開發者 → 會員',
    summary: '建立應用與申請資料欄位 → 管理員審核上架 → 設定 Confidential Client 與雙金鑰輪替 → DemoHub 授權同意與跨站 Silent SSO → 收回授權',
  },
  {
    id: 'S3',
    file: '03-field-change-routing.webm',
    title: '上線後欄位變更分流',
    roles: '開發者 → 會員 → 管理員 → 會員 → 開發者',
    summary: '擴張必要欄位送重審（不中斷既有會員）→ 管理員核准 → 重新授權同意（拒絕不影響既有授權／同意取得新欄位）→ 縮減選填欄位立即生效',
  },
  {
    id: 'S4',
    file: '04-member-security-and-sessions.webm',
    title: '會員帳號安全',
    roles: '會員',
    summary: '啟用第二因子與復原碼 → 2FA 登入與信任裝置 → 登入紀錄與撤銷裝置 → 忘記密碼重設觸發 Security Stamp 踢出舊會話 → 密碼到期強制變更',
  },
  {
    id: 'S5',
    file: '05-admin-governance-circuit-breaker.webm',
    title: '管理員治理、緊急斷路、會員停權與稽核日誌',
    roles: '開發者 → 管理員 → 開發者 → 管理員 → 會員 → 超級管理員',
    summary: '退件修正重送 → 核准上線 → 一鍵緊急斷路使授權立即失效 → 會員停權與復權 → 查閱不可篡改稽核日誌 → 指派／撤銷管理員',
  },
  {
    id: 'S6',
    file: '06-employee-openldap-lifecycle.webm',
    title: '員工帳號（OpenLDAP）全生命週期',
    roles: '超級管理員 → 員工 → 管理員',
    summary: '建立員工帳號與一次性臨時密碼 → 首次登入強制改密碼 → 員工畫面限制 → 重設 LDAP 密碼與停權同步',
  },
  {
    id: 'S7',
    file: '07-social-login.webm',
    title: '社群登入（Mock OIDC）、帳號綁定與 2FA 驗證',
    roles: '會員',
    summary: 'Google 社群首次授權自動註冊登入 → 既有用戶先登入後綁定防護（link-required）→ 會員中心綁定社群帳號 → 啟用 2FA 後社群登入動態顯示可用第二因子驗證',
  },
]

const esc = (s) =>
  s.replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;').replace(/"/g, '&quot;')

const outDir = resolve(process.argv[2] || 'artifacts/scenario-videos')
mkdirSync(outDir, { recursive: true })

const cards = SCENARIOS.map((s) => {
  const recorded = existsSync(join(outDir, s.file))
  const vttFile = s.file.replace(/\.webm$/i, '.vtt')
  const vttPath = join(outDir, vttFile)
  const hasVtt = existsSync(vttPath)
  const statusText = recorded ? (hasVtt ? '已錄製（含字幕）' : '已錄製') : '尚未錄製'
  const statusClass = recorded ? 'recorded' : 'pending'
  const trackTag = hasVtt
    ? `\n      <track kind="subtitles" srclang="zh-Hant" label="繁體中文" src="data:text/vtt;base64,${readFileSync(vttPath).toString('base64')}" default />`
    : ''
  return `<article class="card" data-scenario="${esc(s.id)}">
    <header>
      <span class="badge">${esc(s.id)}</span>
      <span class="status ${statusClass}">${statusText}</span>
    </header>
    <h2>${esc(s.title)}</h2>
    <p class="roles">涵蓋角色：${esc(s.roles)}</p>
    <p class="summary">${esc(s.summary)}</p>
    <video controls preload="metadata" src="./${esc(s.file)}">${trackTag}
    </video>
    <p class="filename">${esc(s.file)}${hasVtt ? ` + ${esc(vttFile)}` : ''}</p>
  </article>`
}).join('\n')

const html = `<!doctype html>
<html lang="zh-Hant">
<head>
  <meta charset="utf-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1" />
  <title>Auth Platform 使用場景操作影片總覽</title>
  <style>
    :root { color-scheme: light dark; font-family: system-ui, -apple-system, sans-serif; }
    body { margin: 0; padding: 24px; background: #0f172a; color: #e2e8f0; }
    h1 { margin: 0 0 8px; font-size: 24px; }
    .subtitle { margin: 0 0 24px; color: #94a3b8; font-size: 14px; }
    .grid { display: grid; grid-template-columns: repeat(auto-fill, minmax(380px, 1fr)); gap: 20px; }
    .card { background: #1e293b; border: 1px solid #334155; border-radius: 10px; padding: 16px; display: flex; flex-direction: column; gap: 10px; }
    header { display: flex; justify-content: space-between; align-items: center; }
    .badge { background: #2563eb; color: #fff; padding: 3px 9px; border-radius: 6px; font-weight: 700; font-size: 13px; }
    .status { font-size: 12px; font-weight: 600; padding: 3px 8px; border-radius: 6px; }
    .status.recorded { background: #14532d; color: #86efac; }
    .status.pending { background: #334155; color: #cbd5e1; }
    h2 { margin: 0; font-size: 16px; line-height: 1.4; }
    .roles { margin: 0; font-size: 13px; color: #93c5fd; }
    .summary { margin: 0; font-size: 13px; color: #cbd5e1; line-height: 1.5; flex: 1; }
    video { width: 100%; border-radius: 6px; background: #020617; aspect-ratio: 16 / 9; }
    .filename { margin: 0; font-size: 12px; color: #64748b; font-family: monospace; }
  </style>
</head>
<body>
  <h1>Auth Platform 完整使用場景操作影片</h1>
  <p class="subtitle">離線展示總覽頁（零外部依賴，可直接以 file:// 開啟）</p>
  <section class="grid">
${cards}
  </section>
</body>
</html>
`

const indexPath = join(outDir, 'index.html')
writeFileSync(indexPath, html, 'utf8')
console.log(`已產生展示頁：${indexPath}`)
