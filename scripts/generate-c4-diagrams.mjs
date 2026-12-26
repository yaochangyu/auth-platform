// C4 model 靜態圖（diagram-design 風格）：由此腳本產出 docs/diagrams/c4-*.svg，禁止手改產出物。
// 規則：CSS 變數、無陰影、正交折線（r=8）、標籤遮罩、繪製順序 zones → arrows → labels → nodes。
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const OUT_DIR = path.resolve(__dirname, '../docs/diagrams');
fs.mkdirSync(OUT_DIR, { recursive: true });

const SANS = "'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', sans-serif";
const MONO = "'Geist Mono', ui-monospace, SFMono-Regular, Menlo, Consolas, monospace";

const esc = (s) => String(s).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');

function measureTextPx(str, fontSize) {
  let units = 0;
  for (const ch of String(str)) {
    const c = ch.codePointAt(0);
    const wide = (c >= 0x2e80 && c <= 0x9fff) || (c >= 0xf900 && c <= 0xfaff) || (c >= 0xff00 && c <= 0xffef) || (c >= 0x3000 && c <= 0x303f);
    units += wide ? 1.02 : 0.62;
  }
  return Math.ceil((units * fontSize + 12) / 4) * 4;
}

const warnings = [];

class Diagram {
  constructor(id, width, height, title, desc) {
    Object.assign(this, { id, width, height, title, desc });
    this.zones = [];
    this.arrows = [];
    this.labels = [];
    this.nodes = [];
    this.legendItems = [];
    this.geo = {};
  }

  zone(x, y, w, h, eyebrow, dx = 12) {
    const ew = Math.max(48, Math.min(240, measureTextPx(eyebrow, 10)));
    this.zones.push(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="8" fill="var(--raised)" fill-opacity="0.45" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>
  <rect x="${x + dx}" y="${y + 4}" width="${ew}" height="16" rx="2" fill="var(--svg-paper)"/>
  <text x="${x + dx + ew / 2}" y="${y + 16}" fill="var(--muted)" font-size="10" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(eyebrow)}</text>`);
  }

  // kind: solid（本系統）| external（外部，虛線）| accent（焦點）
  node(key, x, y, w, h, title, sub = '', kind = 'solid') {
    this.geo[key] = { x, y, w, h };
    const accent = kind === 'accent';
    const fill = accent ? 'var(--svg-accent-fill)' : 'var(--svg-node)';
    const stroke = accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
    const sw = accent ? '1.6' : '1.2';
    const dash = kind === 'external' ? ' stroke-dasharray="4,3"' : '';
    const tc = accent ? 'var(--svg-accent)' : 'var(--ink)';
    const tall = h > 100;
    const ty = tall ? y + Math.round(h / 2) - 2 : sub ? y + Math.round(h * 0.44) : y + Math.round(h * 0.56);
    const sy = tall ? y + Math.round(h / 2) + 18 : y + Math.round(h * 0.74);
    if (measureTextPx(title, 12) > w - 4) warnings.push(`${this.id}: 節點「${title}」標題過寬`);
    if (sub && measureTextPx(sub, 10) > w - 4) warnings.push(`${this.id}: 節點「${title}」副標過寬`);
    const subEl = sub
      ? `<text x="${x + w / 2}" y="${sy}" fill="var(--muted)" font-size="10" font-family="${MONO}" text-anchor="middle">${esc(sub)}</text>`
      : '';
    this.nodes.push(`<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="6" fill="var(--svg-paper)"/>
  <rect x="${x}" y="${y}" width="${w}" height="${h}" rx="6" fill="${fill}" stroke="${stroke}" stroke-width="${sw}"${dash}/>
  <text x="${x + w / 2}" y="${ty}" fill="${tc}" font-size="12" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(title)}</text>
  ${subEl}`);
  }

  // 連接埠：f 為沿邊比例
  L(k, f = 0.5) { const g = this.geo[k]; return [g.x, g.y + Math.round(g.h * f)]; }
  R(k, f = 0.5) { const g = this.geo[k]; return [g.x + g.w, g.y + Math.round(g.h * f)]; }
  T(k, f = 0.5) { const g = this.geo[k]; return [g.x + Math.round(g.w * f), g.y]; }
  B(k, f = 0.5) { const g = this.geo[k]; return [g.x + Math.round(g.w * f), g.y + g.h]; }

  // pts：折線頂點（正交），opts: { label, seg, accent, dashed, labelSide: 'left'|'right'|'below', lx }
  edge(pts, opts = {}) {
    const { accent = false, dashed = false } = opts;
    const stroke = accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
    const sw = accent ? '1.6' : '1.2';
    const dash = dashed ? ' stroke-dasharray="4,3"' : '';
    const mk = accent ? `url(#${this.id}-arrow-accent)` : `url(#${this.id}-arrow)`;
    for (let i = 1; i < pts.length; i += 1) {
      if (pts[i][0] !== pts[i - 1][0] && pts[i][1] !== pts[i - 1][1]) warnings.push(`${this.id}: 斜線 ${pts[i - 1]}→${pts[i]}`);
    }
    let d = `M ${pts[0][0]},${pts[0][1]}`;
    for (let i = 1; i < pts.length - 1; i += 1) {
      const [p0, p1, p2] = [pts[i - 1], pts[i], pts[i + 1]];
      const d1 = Math.abs(p1[0] - p0[0]) + Math.abs(p1[1] - p0[1]);
      const d2 = Math.abs(p2[0] - p1[0]) + Math.abs(p2[1] - p1[1]);
      const r = Math.min(8, d1 / 2, d2 / 2);
      const u1 = [Math.sign(p1[0] - p0[0]), Math.sign(p1[1] - p0[1])];
      const u2 = [Math.sign(p2[0] - p1[0]), Math.sign(p2[1] - p1[1])];
      d += ` L ${p1[0] - u1[0] * r},${p1[1] - u1[1] * r} Q ${p1[0]},${p1[1]} ${p1[0] + u2[0] * r},${p1[1] + u2[1] * r}`;
    }
    d += ` L ${pts[pts.length - 1][0]},${pts[pts.length - 1][1]}`;
    this.arrows.push(`<path d="${d}" fill="none" stroke="${stroke}" stroke-width="${sw}"${dash} marker-end="${mk}"/>`);

    if (!opts.label) return;
    // 選標籤所在線段：預設最長
    let best = 1;
    if (opts.seg) best = opts.seg;
    else {
      let bl = -1;
      for (let i = 1; i < pts.length; i += 1) {
        const len = Math.abs(pts[i][0] - pts[i - 1][0]) + Math.abs(pts[i][1] - pts[i - 1][1]);
        if (len > bl) { bl = len; best = i; }
      }
    }
    const a = pts[best - 1];
    const b = pts[best];
    const text = opts.label;
    const ascii = /^[\x20-\x7e]+$/.test(text);
    const fs10 = ascii ? 10 : 12;
    const w = Math.max(24, Math.min(196, measureTextPx(text, fs10)));
    const fill = accent ? 'var(--svg-accent)' : 'var(--ink2)';
    const ff = ascii ? MONO : SANS;
    let rx;
    let ry;
    if (a[1] === b[1]) {
      const cx = opts.lx ?? Math.round((a[0] + b[0]) / 2);
      rx = cx - w / 2;
      ry = opts.labelSide === 'below' ? a[1] + 6 : a[1] - 22;
    } else {
      const cy = opts.ly ?? Math.round((a[1] + b[1]) / 2);
      ry = cy - 8;
      rx = opts.labelSide === 'left' ? a[0] - 8 - w : a[0] + 8;
    }
    this.labels.push(`<rect x="${rx}" y="${ry}" width="${w}" height="16" rx="2" fill="var(--svg-paper)"/>
  <text x="${rx + w / 2}" y="${ry + 12}" fill="${fill}" font-size="${fs10}" font-weight="500" font-family="${ff}" text-anchor="middle">${esc(text)}</text>`);
  }

  legend(items) { this.legendItems = items; }

  svg() {
    const parts = [...this.zones, ...this.arrows, ...this.labels, ...this.nodes];
    let H = this.height;
    if (this.legendItems.length) {
      const ly = this.height - 28;
      let lx = 24;
      const leg = [];
      for (const it of this.legendItems) {
        const stroke = it.accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
        const fill = it.accent ? 'var(--svg-accent-fill)' : 'var(--svg-node)';
        const dash = it.dashed ? ' stroke-dasharray="4,3"' : '';
        leg.push(`<rect x="${lx}" y="${ly}" width="24" height="12" rx="3" fill="${fill}" stroke="${stroke}" stroke-width="1.2"${dash}/>`);
        const tw = measureTextPx(it.label, 11);
        leg.push(`<text x="${lx + 32}" y="${ly + 10}" fill="var(--muted)" font-size="11" font-family="${SANS}">${esc(it.label)}</text>`);
        lx += 32 + tw + 16;
      }
      parts.push(...leg);
    }
    return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${this.width} ${H}" role="img" aria-labelledby="${this.id}-title ${this.id}-desc" style="min-width:${this.width}px;width:100%;height:auto;display:block">
  <title id="${this.id}-title">${esc(this.title)}</title>
  <desc id="${this.id}-desc">${esc(this.desc)}</desc>
  <defs>
    <marker id="${this.id}-arrow" markerWidth="8" markerHeight="6" refX="7" refY="3" orient="auto">
      <polygon points="0 0, 8 3, 0 6" fill="var(--svg-stroke)"/>
    </marker>
    <marker id="${this.id}-arrow-accent" markerWidth="8" markerHeight="6" refX="7" refY="3" orient="auto">
      <polygon points="0 0, 8 3, 0 6" fill="var(--svg-accent)"/>
    </marker>
  </defs>
  <rect x="0" y="0" width="${this.width}" height="${H}" rx="8" fill="var(--svg-paper)"/>
  ${parts.join('\n  ')}
</svg>\n`;
  }
}

const LEGEND = [
  { label: '人員／本系統元件' },
  { label: '外部系統', dashed: true },
];

// ---------------------------------------------------------------------------
// 01 系統脈絡
// ---------------------------------------------------------------------------
function buildContext() {
  const d = new Diagram('c401', 920, 424, 'Auth Platform 系統脈絡圖（C4 Level 1）', '會員、開發者、管理員與第三方應用透過 Auth Platform 完成身分驗證與授權，平台對外依賴 SMTP、簡訊與 GeoIP');
  d.node('member', 40, 40, 148, 52, '會員', '註冊、登入、授權');
  d.node('developer', 40, 128, 148, 52, '開發者', '申請並管理串接');
  d.node('admin', 40, 216, 148, 52, '系統管理員', '審核、斷路器');
  d.node('third', 40, 304, 148, 52, '第三方應用', 'OAuth client / S2S');
  d.node('platform', 372, 24, 176, 348, 'Auth Platform', 'OAuth 2.1 / OIDC 身分中心', 'accent');
  d.node('smtp', 732, 84, 148, 52, 'SMTP 郵件服務', 'Mailpit（開發）', 'external');
  d.node('sms', 732, 172, 148, 52, '三竹簡訊', 'smspit（開發）', 'external');
  d.node('geo', 732, 260, 148, 52, 'MaxMind GeoLite2', '離線 .mmdb', 'external');
  d.edge([[188, 66], [372, 66]], { label: '註冊、登入、同意授權', accent: true });
  d.edge([[188, 154], [372, 154]], { label: '管理應用與金鑰' });
  d.edge([[188, 242], [372, 242]], { label: '審核與停用應用' });
  d.edge([[188, 330], [372, 330]], { label: 'OAuth／HMAC 呼叫' });
  d.edge([[548, 110], [732, 110]], { label: 'SMTP 寄通知信', dashed: true });
  d.edge([[548, 198], [732, 198]], { label: 'HTTP 寄簡訊 OTP', dashed: true });
  d.edge([[548, 286], [732, 286]], { label: '查詢 IP 所在地' });
  d.legend(LEGEND);
  return d;
}

// ---------------------------------------------------------------------------
// 02 容器
// ---------------------------------------------------------------------------
function buildContainers() {
  const d = new Diagram('c402', 1040, 524, 'Auth Platform 容器圖（C4 Level 2）', '三個前端、identity-api、developer-api、admin-api、共用 PostgreSQL 與 openldap 員工目錄的呼叫關係（identity-api 以 LDAPS 連接 openldap），以及外部的第三方應用與郵件閘道');
  // Row A：人員與第三方
  d.node('dev', 52, 24, 124, 52, '開發者', '', 'solid');
  d.node('member', 396, 24, 124, 52, '會員', '', 'solid');
  d.node('third', 536, 24, 124, 52, '第三方應用', 'OAuth client', 'external');
  d.node('admin', 860, 24, 124, 52, '管理員', '', 'solid');
  // Row B：前端
  d.node('devweb', 40, 140, 148, 52, 'developer-web', 'Vue 3 :8092');
  d.node('memberweb', 388, 140, 140, 52, 'member-web', 'Vue 3 :8080');
  d.node('adminweb', 848, 140, 148, 52, 'admin-web', 'Vue 3 :8093');
  // Row C：後端
  d.node('devapi', 40, 260, 148, 64, 'developer-api', '應用、API Key');
  d.node('identity', 308, 260, 420, 64, 'identity-api', '會員 API :8080 ＋ OAuth/OIDC :8091（OpenIddict）', 'accent');
  d.node('adminapi', 848, 260, 148, 64, 'admin-api', '審核、斷路器');
  // Row D：資料與外部
  d.node('db', 372, 396, 124, 52, 'PostgreSQL', '共用資料庫');
  d.node('mail', 540, 396, 124, 52, 'SMTP／簡訊', 'Mailpit、三竹', 'external');
  d.node('openldap', 700, 396, 124, 52, 'openldap', '員工目錄');

  d.edge([[114, 76], [114, 140]], { label: 'HTTPS' });
  d.edge([[458, 76], [458, 140]], { label: 'HTTPS' });
  d.edge([[922, 76], [922, 140]], { label: 'HTTPS' });
  d.edge([[114, 192], [114, 260]], { label: 'Bearer' });
  d.edge([[458, 192], [458, 260]], { label: 'API + Cookie', accent: true });
  d.edge([[922, 192], [922, 260]], { label: 'Bearer' });
  d.edge([[598, 76], [598, 260]], { label: '授權碼換票、UserInfo', accent: true, ly: 168 });
  d.edge([[188, 292], [308, 292]], { label: '驗證 JWT' });
  d.edge([[848, 292], [728, 292]], { label: '驗證 JWT' });
  d.edge([[434, 324], [434, 396]], { label: 'EF Core' });
  d.edge([[602, 324], [602, 396]], { label: '寄信、OTP', dashed: true });
  d.edge([[712, 324], [712, 396]], { label: 'LDAPS' });
  d.edge([[114, 324], [114, 422], [372, 422]], { label: 'EF Core', lx: 243 });
  d.edge([[922, 324], [922, 484], [434, 484], [434, 448]], { label: 'EF Core', lx: 700 });
  d.legend(LEGEND.concat([{ label: '授權中心（焦點）', accent: true }]));
  return d;
}

// ---------------------------------------------------------------------------
// 03 元件（identity-api）
// ---------------------------------------------------------------------------
function buildComponents() {
  const d = new Diagram('c403', 1124, 680, 'identity-api 元件圖（C4 Level 3）', 'identity-api 內的控制器、用例、OpenIddict 授權端點、Consent 票據、金鑰、背景寄信與 LDAP 比對 Worker，以及它們對 PostgreSQL、郵件閘道與 openldap 員工目錄的存取');
  const W = 148;
  const H = 56;
  const cx = [24, 256, 488, 720, 952];
  const ry = [60, 156, 252, 348, 444];
  d.zone(240, 24, 644, 588, 'identity-api（單一程序 :8080 / :8091）');
  d.node('web', cx[0], ry[0], W, H, 'member-web', '會員中心 SPA');
  d.node('client', cx[0], ry[3], W, H, 'OAuth Client', '第三方／後台', 'external');
  d.node('ctl', cx[1], ry[0], W, H, 'Controllers', 'Auth／Member');
  d.node('consent', cx[1], ry[1], W, H, 'Consent', 'Scope 只可縮減');
  d.node('authz', cx[1], ry[2], W, H, 'Authorization', '/authorize · PKCE');
  d.node('userinfo', cx[1], ry[3], W, H, 'UserInfo', 'email、nickname');
  d.node('token', cx[1], ry[4], W, H, 'Token', '換票、Refresh 輪替');
  d.node('handlers', cx[2], ry[0], W, H, 'Handlers', '登入、註冊等用例');
  d.node('ticket', cx[2], ry[1], W, H, 'ConsentTicket', '5 分鐘單次票據');
  d.node('seam', cx[2], ry[2], W, H, 'Directories', 'Member／Session');
  d.node('keys', cx[2], ry[4], W, H, 'KeyStore', 'RS256、JWKS', 'accent');
  d.node('domain', cx[3], ry[0], W, H, 'Domain Policies', 'LoginBackoff、Session');
  d.node('geo', cx[3], ry[1], W, H, 'GeoIpLookup', 'MaxMind IP→地點');
  d.node('outbox', cx[3], ry[3], W, H, 'EmailWorker', 'Outbox 非同步寄信');
  d.node('db', cx[4], ry[2], W, H, 'PostgreSQL', '兩個 DbContext');
  d.node('mail', cx[4], ry[4], W, H, 'SMTP／簡訊', 'Mailpit、三竹', 'external');
  d.node('ldapWorker', cx[2], 540, W, H, 'LdapWorker', '定期比對目錄');
  d.node('directory', cx[3], 540, W, H, 'LdapDirectory', '認證、帳號管理');
  d.node('openldap', cx[4], 540, W, H, 'openldap', '員工目錄');

  d.edge([d.R('web', 0.5), d.L('ctl', 0.5)], { label: 'API' });
  d.edge([d.R('web', 0.75), [214, 102], [214, 184], d.L('consent', 0.5)], { label: '同意', seg: 2 });
  d.edge([d.R('client', 0.5), d.L('userinfo', 0.5)], { label: 'Bearer', lx: 230 });
  d.edge([d.R('client', 0.25), [204, 362], [204, 280], d.L('authz', 0.5)], { label: '授權', accent: true, seg: 2 });
  d.edge([d.R('client', 0.75), [204, 390], [204, 472], d.L('token', 0.5)], { label: '換票', seg: 2 });
  d.edge([d.R('ctl', 0.5), d.L('handlers', 0.5)], { label: '委派' });
  d.edge([d.R('handlers', 0.25), d.L('domain', 0.25)], { label: '規則', lx: 700 });
  d.edge([d.R('handlers', 0.5), [690, 88], [690, 184], d.L('geo', 0.5)]);
  d.edge([d.R('handlers', 0.75), [658, 102], [658, 266], d.L('db', 0.25)], { label: '讀寫會員', lx: 805 });
  d.edge([d.R('consent', 1 / 3), d.L('ticket', 1 / 3)], { label: '消耗' });
  d.edge([d.R('authz', 0.25), [446, 266], [446, 193], d.L('ticket', 2 / 3)], { label: '簽發', seg: 2 });
  d.edge([d.R('authz', 0.75), d.L('seam', 0.75)], { label: '驗 Session' });
  d.edge([d.R('token', 0.5), d.L('keys', 0.5)], { label: '簽 JWT', accent: true });
  d.edge([d.R('seam', 0.75), d.L('db', 0.75)], { label: '查詢', lx: 880 });
  d.edge([d.R('outbox', 0.3), [1026, 365], d.B('db', 0.5)], { label: 'Outbox', seg: 1 });
  d.edge([d.R('outbox', 0.7), [910, 387], [910, 472], d.L('mail', 0.5)], { label: 'SMTP', dashed: true, seg: 2 });
  d.edge([d.T('handlers', 0.5), [562, 44], [674, 44], [674, 520], [794, 520], d.T('directory', 0.5)], { label: '員工帳號', seg: 3, ly: 520, labelSide: 'left' });
  d.edge([d.R('ldapWorker', 0.5), d.L('directory', 0.5)], { label: '讀寫條目' });
  d.edge([d.B('ldapWorker', 0.5), [562, 624], [1112, 624], [1112, 280], d.R('db', 0.5)], { label: '比對、撤銷 Session', seg: 2, lx: 837, labelSide: 'below' });
  d.edge([d.R('directory', 0.5), d.L('openldap', 0.5)], { label: 'LDAPS' });
  d.legend(LEGEND.concat([{ label: '金鑰（焦點）', accent: true }]));
  return d;
}

// ---------------------------------------------------------------------------
// 04 動態：OAuth 授權碼 + Consent（循序）
// ---------------------------------------------------------------------------
function buildDynamic() {
  const id = 'c404';
  const W = 920;
  const actors = [
    { label: '第三方應用', sub: 'Web / Native', kind: 'external' },
    { label: 'member-web', sub: '登入與 Consent 頁' },
    { label: 'identity-api', sub: 'OpenIddict', kind: 'accent' },
    { label: 'PostgreSQL', sub: '會員、Session、授權' },
  ];
  const centers = [110, 340, 570, 800];
  const aw = 160;
  const ah = 52;
  const steps = [
    { f: 0, t: 2, label: '1. GET /authorize（PKCE S256）', kind: 'accent' },
    { f: 2, t: 1, label: '2. 導向登入／帶 consent_id', kind: 'sync' },
    { f: 1, t: 2, label: '3. 提交同意（Scope 只可縮減）', kind: 'sync' },
    { f: 2, t: 0, label: '4. 302 回 redirect_uri 帶 code', kind: 'return' },
    { f: 0, t: 2, label: '5. POST /token（code＋verifier）', kind: 'accent' },
    { f: 2, t: 3, label: '6. 驗證授權並寫入 Token', kind: 'sync' },
    { f: 0, t: 2, label: '7. GET /userinfo（Bearer JWT）', kind: 'sync' },
    { f: 2, t: 0, label: '8. email、nickname（依 scope）', kind: 'return' },
  ];
  const y0 = 24 + ah + 36;
  const pitch = 44;
  const H = y0 + pitch * steps.length + 28;
  const lifelines = [];
  const arrows = [];
  const labels = [];
  const nodes = [];
  const lifeEnd = H - 16;
  centers.forEach((c) => lifelines.push(`<line x1="${c}" y1="${24 + ah}" x2="${c}" y2="${lifeEnd}" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>`));
  steps.forEach((s, i) => {
    const y = y0 + pitch * i;
    const dir = centers[s.t] > centers[s.f] ? 1 : -1;
    const x1 = centers[s.f] + dir * 4;
    const x2 = centers[s.t] - dir * 4;
    const accent = s.kind === 'accent';
    const stroke = accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
    const dash = s.kind === 'return' ? ' stroke-dasharray="4,3"' : '';
    arrows.push(`<line x1="${x1}" y1="${y}" x2="${x2}" y2="${y}" stroke="${stroke}" stroke-width="${accent ? 1.6 : 1.2}"${dash} marker-end="url(#${id}-arrow${accent ? '-accent' : ''})"/>`);
    const ascii = /^[\x20-\x7e]+$/.test(s.label);
    const fsz = ascii ? 10 : 12;
    const w = Math.min(196, measureTextPx(s.label, fsz));
    const mx = Math.round((centers[s.f] + centers[s.t]) / 2 / 4) * 4;
    labels.push(`<rect x="${mx - w / 2}" y="${y - 22}" width="${w}" height="16" rx="2" fill="var(--svg-paper)"/>
  <text x="${mx}" y="${y - 10}" fill="${accent ? 'var(--svg-accent)' : 'var(--ink2)'}" font-size="${fsz}" font-weight="500" font-family="${ascii ? MONO : SANS}" text-anchor="middle">${esc(s.label)}</text>`);
  });
  actors.forEach((a, i) => {
    const x = centers[i] - aw / 2;
    const accent = a.kind === 'accent';
    nodes.push(`<rect x="${x}" y="24" width="${aw}" height="${ah}" rx="6" fill="var(--svg-paper)"/>
  <rect x="${x}" y="24" width="${aw}" height="${ah}" rx="6" fill="${accent ? 'var(--svg-accent-fill)' : 'var(--svg-node)'}" stroke="${accent ? 'var(--svg-accent)' : 'var(--svg-stroke)'}" stroke-width="${accent ? 1.6 : 1.2}"${a.kind === 'external' ? ' stroke-dasharray="4,3"' : ''}/>
  <text x="${centers[i]}" y="${24 + Math.round(ah * 0.44)}" fill="${accent ? 'var(--svg-accent)' : 'var(--ink)'}" font-size="12" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(a.label)}</text>
  <text x="${centers[i]}" y="${24 + Math.round(ah * 0.74)}" fill="var(--muted)" font-size="10" font-family="${MONO}" text-anchor="middle">${esc(a.sub)}</text>`);
  });
  const d = new Diagram(id, W, H, 'OAuth 2.1 授權碼與 Consent 動態流程（C4 Dynamic）', '第三方應用經 PKCE 授權、會員同意、換票，最後以 Bearer 取得 email 與 nickname 的八個步驟');
  d.zones = lifelines;
  d.arrows = arrows;
  d.labels = labels;
  d.nodes = nodes;
  return d;
}

// ---------------------------------------------------------------------------
// 05 部署（docker compose）
// ---------------------------------------------------------------------------
function buildDeployment() {
  const d = new Diagram('c405', 1016, 596, 'docker compose 部署圖（C4 Deployment）', '使用者瀏覽器連到三個 nginx 前端與三個 .NET API，資料落在 PostgreSQL 與 Docker Volume，郵件與簡訊走 mailpit 與 smspit；openldap 為員工目錄，identity-api 以 LDAPS 連接');
  d.zone(16, 112, 984, 436, 'Docker Host（docker compose）', 150);
  d.node('browser', 24, 24, 968, 44, '使用者瀏覽器', '三個 SPA', 'external');
  d.node('devweb', 24, 148, 132, 52, 'developer-web', 'nginx :8092');
  d.node('memberweb', 438, 148, 140, 52, 'member-web', 'nginx :8080');
  d.node('adminweb', 860, 148, 132, 52, 'admin-web', 'nginx :8093');
  d.node('devapi', 24, 268, 132, 64, 'developer-api', '.NET 10');
  d.node('identity', 232, 268, 552, 64, 'identity-api', '.NET 10 · :8080 會員 API / :8091 OAuth', 'accent');
  d.node('adminapi', 860, 268, 132, 64, 'admin-api', '.NET 10');
  d.node('pg', 232, 404, 120, 52, 'postgres', '16-alpine');
  d.node('vol', 376, 404, 120, 52, 'Volumes', '金鑰、資料、LDAP');
  d.node('mailpit', 520, 404, 120, 52, 'mailpit', ':1025 / :8025');
  d.node('smspit', 664, 404, 120, 52, 'smspit', ':8026');
  d.node('openldap', 798, 404, 112, 52, 'openldap', '員工目錄');

  d.edge([[90, 68], [90, 148]], { label: 'HTTP' });
  d.edge([[508, 68], [508, 148]], { label: 'HTTP' });
  d.edge([[926, 68], [926, 148]], { label: 'HTTP' });
  d.edge([[90, 200], [90, 268]], { label: 'API' });
  d.edge([[508, 200], [508, 268]], { label: 'API／OAuth', accent: true });
  d.edge([[926, 200], [926, 268]], { label: 'API' });
  d.edge([[292, 332], [292, 404]], { label: 'Npgsql' });
  d.edge([[436, 332], [436, 404]], { label: '金鑰、CA' });
  d.edge([[580, 332], [580, 404]], { label: 'SMTP', dashed: true });
  d.edge([[724, 332], [724, 404]], { label: 'HTTP', dashed: true });
  d.edge([[770, 332], [770, 368], [854, 368], [854, 404]], { label: 'LDAPS', seg: 1 });
  d.edge([[854, 456], [854, 470], [436, 470], [436, 456]], { label: 'ldap-*', seg: 1 });
  d.edge([[90, 332], [90, 430], [232, 430]], { label: 'Npgsql', seg: 2, lx: 161 });
  d.edge([[926, 332], [926, 500], [292, 500], [292, 456]], { label: 'Npgsql', lx: 600, labelSide: 'below' });
  d.legend(LEGEND.concat([{ label: '授權中心（焦點）', accent: true }]));
  return d;
}

// ---------------------------------------------------------------------------
// 06 Demo Hub
// ---------------------------------------------------------------------------
function buildDemoHub() {
  const d = new Diagram('c406', 920, 416, 'Demo Hub 示範環境（選配）', 'demo-hub 模擬第三方站台，對 identity-api 走 OAuth、對 developer-api 建立應用、向 Mailpit 讀取驗證信');
  d.node('visitor', 24, 174, 148, 52, '示範操作者', '', 'solid');
  d.node('hub', 232, 140, 192, 120, 'demo-hub', 'ASP.NET Core + Vue :8094', 'accent');
  d.node('identity', 660, 78, 148, 52, 'identity-api', 'OAuth/OIDC :8091');
  d.node('devapi', 660, 174, 148, 52, 'developer-api', '應用與金鑰管理');
  d.node('mailpit', 660, 270, 148, 52, 'Mailpit', '收信 API :8025', 'external');
  d.edge([[172, 200], [232, 200]], { label: '操作' });
  d.edge([d.R('hub', 0.25), [500, 170], [500, 104], d.L('identity', 0.5)], { label: 'OAuth 授權碼流程', seg: 3, accent: true });
  d.edge([d.R('hub', 0.5), d.L('devapi', 0.5)], { label: '建立應用、取金鑰' });
  d.edge([d.R('hub', 0.75), [500, 230], [500, 296], d.L('mailpit', 0.5)], { label: '讀取驗證信', seg: 3, dashed: true });
  d.legend(LEGEND.concat([{ label: '模擬第三方（焦點）', accent: true }]));
  return d;
}

const OUTPUTS = [
  ['c4-01-context.svg', buildContext],
  ['c4-02-containers.svg', buildContainers],
  ['c4-03-components-identity-api.svg', buildComponents],
  ['c4-04-dynamic-oauth-consent.svg', buildDynamic],
  ['c4-05-deployment.svg', buildDeployment],
  ['c4-06-demo-hub.svg', buildDemoHub],
];

for (const [file, build] of OUTPUTS) {
  fs.writeFileSync(path.join(OUT_DIR, file), build().svg(), 'utf8');
  console.log(`Generated: ${file}`);
}
if (warnings.length) {
  console.warn('\n警告：');
  for (const w of warnings) console.warn(`- ${w}`);
}
