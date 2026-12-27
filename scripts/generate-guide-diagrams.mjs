import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const OUT_DIR = path.resolve(__dirname, '../docs/diagrams');
fs.mkdirSync(OUT_DIR, { recursive: true });

const SANS = "'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', sans-serif";
const MONO = "'Geist Mono', ui-monospace, SFMono-Regular, Menlo, Consolas, monospace";

function esc(s) {
  return String(s).replaceAll('&', '&amp;').replaceAll('<', '&lt;').replaceAll('>', '&gt;').replaceAll('"', '&quot;');
}

// 計算 CJK + Latin 混排字寬（嚴格依 style-guide.md 寬度預算）
function measureTextPx(str, fontSize) {
  let units = 0;
  for (const ch of String(str)) {
    const code = ch.codePointAt(0);
    // 全形 / 中日韓 / 全形標點算 1em，其餘算 0.62em
    if (
      (code >= 0x2e80 && code <= 0x9fff) ||
      (code >= 0xf900 && code <= 0xfaff) ||
      (code >= 0xff00 && code <= 0xffef) ||
      (code >= 0x3000 && code <= 0x303f)
    ) {
      units += 1.02;
    } else {
      units += 0.62;
    }
  }
  return Math.ceil((units * fontSize + 12) / 4) * 4;
}

function defsBlock(prefix) {
  return `<defs>
    <marker id="${prefix}-arrow" markerWidth="8" markerHeight="6" refX="7" refY="3" orient="auto">
      <polygon points="0 0, 8 3, 0 6" fill="var(--svg-stroke)"/>
    </marker>
    <marker id="${prefix}-arrow-accent" markerWidth="8" markerHeight="6" refX="7" refY="3" orient="auto">
      <polygon points="0 0, 8 3, 0 6" fill="var(--svg-accent)"/>
    </marker>
    <marker id="${prefix}-arrow-open" markerWidth="8" markerHeight="6" refX="7" refY="3" orient="auto">
      <polyline points="0 0, 8 3, 0 6" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2"/>
    </marker>
  </defs>`;
}

function svgWrap(id, width, height, title, desc, body) {
  return `<svg xmlns="http://www.w3.org/2000/svg" viewBox="0 0 ${width} ${height}" role="img" aria-labelledby="${id}-title ${id}-desc" style="min-width:${width}px;width:100%;height:auto;display:block">
  <title id="${id}-title">${esc(title)}</title>
  <desc id="${id}-desc">${esc(desc)}</desc>
  ${defsBlock(id)}
  <rect x="0" y="0" width="${width}" height="${height}" rx="8" fill="var(--svg-paper)"/>
  ${body}
</svg>\n`;
}

// 畫標籤遮罩 + 文字（確保所有遮罩都在 Nodes 之前繪製，且遮罩字體 ≥ 12px 繁中）
function arrowLabel(x, y, text, accent = false) {
  const isAscii = /^[\x20-\x7e]+$/.test(text);
  const fontSize = isAscii ? 10 : 12;
  const w = Math.max(24, Math.min(196, measureTextPx(text, fontSize)));
  const h = 16;
  const rx = x - w / 2;
  const ry = y - 12;
  const fill = accent ? 'var(--svg-accent)' : 'var(--ink2)';
  const ff = isAscii ? MONO : SANS;
  return `<rect x="${rx}" y="${ry}" width="${w}" height="${h}" rx="2" fill="var(--svg-paper)"/>
  <text x="${x}" y="${y}" fill="${fill}" font-size="${fontSize}" font-weight="500" font-family="${ff}" text-anchor="middle">${esc(text)}</text>`;
}

function drawZone(x, y, w, h, eyebrow) {
  const ew = Math.max(48, Math.min(180, measureTextPx(eyebrow, 10)));
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="8" fill="var(--raised)" fill-opacity="0.45" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>
  <rect x="${x + 12}" y="${y + 4}" width="${ew}" height="16" rx="2" fill="var(--svg-paper)"/>
  <text x="${x + 12 + ew / 2}" y="${y + 16}" fill="var(--muted)" font-size="10" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(eyebrow)}</text>`;
}

function drawNode(x, y, w, h, title, sub = '', { accent = false, dashed = false } = {}) {
  const fill = accent ? 'var(--svg-accent-fill)' : 'var(--svg-node)';
  const stroke = accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
  const sw = accent ? '1.6' : '1.2';
  const dash = dashed ? ' stroke-dasharray="4,3"' : '';
  const titleColor = accent ? 'var(--svg-accent)' : 'var(--ink)';
  const titleY = sub ? y + Math.round(h * 0.44) : y + Math.round(h * 0.56);
  const subEl = sub
    ? `<text x="${x + w / 2}" y="${y + Math.round(h * 0.74)}" fill="var(--muted)" font-size="10" font-family="${MONO}" text-anchor="middle">${esc(sub)}</text>`
    : '';
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="6" fill="var(--svg-paper)"/>
  <rect x="${x}" y="${y}" width="${w}" height="${h}" rx="6" fill="${fill}" stroke="${stroke}" stroke-width="${sw}"${dash}/>
  <text x="${x + w / 2}" y="${titleY}" fill="${titleColor}" font-size="12" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(title)}</text>
  ${subEl}`;
}

// =========================================================================
// Sequence Diagram 建置器（嚴格遵守 paint order、4px 網格與無重疊連線）
// =========================================================================
function buildSequenceDiagram({ id, title, desc, actors, steps, width = 920 }) {
  // actors: [{ label, sub, accent? }]
  // steps:
  //  - { type: 'msg', from, to, label, kind: 'sync'|'return'|'async'|'accent', self? }
  //  - { type: 'fragment', kind: 'ALT'|'OPT'|'LOOP', guard, guard2?, region1Steps, region2Steps? }
  const marginX = 36;
  const actorW = 148;
  const actorH = 48;
  const actorY = 24;
  const n = actors.length;
  const usableW = width - marginX * 2 - actorW;
  const centers = actors.map((_, i) => Math.round((marginX + actorW / 2 + (n > 1 ? (usableW * i) / (n - 1) : 0)) / 4) * 4);

  const zonesLayer = [];
  const lifelinesLayer = [];
  const activationsLayer = [];
  const arrowsLayer = [];
  const labelsLayer = [];
  const nodesLayer = [];

  let curY = actorY + actorH + 28; // 第一條訊息 y

  function emitMessage(step, y) {
    const x1 = centers[step.from];
    const x2 = centers[step.to];
    const isAccent = step.kind === 'accent';
    const isReturn = step.kind === 'return';
    const isAsync = step.kind === 'async';
    const stroke = isAccent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
    const sw = isAccent ? '1.6' : '1.2';
    const dash = isReturn || isAsync ? ' stroke-dasharray="4,3"' : '';
    const marker = isAccent
      ? `url(#${id}-arrow-accent)`
      : isAsync
      ? `url(#${id}-arrow-open)`
      : `url(#${id}-arrow)`;

    if (step.from === step.to) {
      // Self-message 正交迴圈（純水平/垂直/r=8轉角）
      const loopW = 36;
      const loopH = 24;
      const d = `M ${x1},${y} H ${x1 + loopW - 8} Q ${x1 + loopW},${y} ${x1 + loopW},${y + 8} V ${y + loopH - 8} Q ${x1 + loopW},${y + loopH} ${x1 + loopW - 8},${y + loopH} H ${x1 + 4}`;
      arrowsLayer.push(`<path d="${d}" fill="none" stroke="${stroke}" stroke-width="${sw}"${dash} marker-end="${marker}"/>`);
      labelsLayer.push(arrowLabel(x1 + loopW + 84, y + 16, step.label, isAccent));
      return 48;
    }

    const dir = x2 > x1 ? 1 : -1;
    // 離開或進入 activation 條邊緣或 lifeline 中心（避免貼邊）
    const sx = x1 + dir * 4;
    const ex = x2 - dir * 4;
    arrowsLayer.push(`<line x1="${sx}" y1="${y}" x2="${ex}" y2="${y}" stroke="${stroke}" stroke-width="${sw}"${dash} marker-end="${marker}"/>`);
    const midX = Math.round((x1 + x2) / 2 / 4) * 4;
    labelsLayer.push(arrowLabel(midX, y - 8, step.label, isAccent));
    return 44;
  }

  for (const item of steps) {
    if (item.type === 'msg') {
      curY += emitMessage(item, curY);
    } else if (item.type === 'fragment') {
      const involved = new Set();
      for (const s of [...item.region1Steps, ...(item.region2Steps || [])]) {
        involved.add(s.from);
        involved.add(s.to);
      }
      const minIdx = Math.min(...involved);
      const maxIdx = Math.max(...involved);
      const fx = centers[minIdx] - 48;
      const fxRight = Math.max(centers[maxIdx] + 48, centers[minIdx] + 240);
      const fw = Math.min(width - 16 - fx, fxRight - fx);
      const fy = curY - 12;

      const tabW = 52;
      curY += 32; // tab + guard 空間
      const guardY = fy + 28;
      const guard1W = Math.min(196, measureTextPx(item.guard, 11));
      labelsLayer.push(`<rect x="${fx + 12}" y="${guardY - 12}" width="${guard1W}" height="16" rx="2" fill="var(--svg-paper)"/>`);
      labelsLayer.push(`<text x="${fx + 16}" y="${guardY}" fill="var(--muted)" font-size="11" font-family="${MONO}">${esc(item.guard)}</text>`);
      curY += 16;

      for (const s of item.region1Steps) {
        curY += emitMessage(s, curY);
      }

      if (item.region2Steps && item.region2Steps.length > 0) {
        const divY = curY - 12;
        zonesLayer.push(`<line x1="${fx + 8}" y1="${divY}" x2="${fx + fw - 8}" y2="${divY}" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>`);
        if (item.guard2) {
          const g2y = divY + 20;
          const guard2W = Math.min(196, measureTextPx(item.guard2, 11));
          labelsLayer.push(`<rect x="${fx + 12}" y="${g2y - 12}" width="${guard2W}" height="16" rx="2" fill="var(--svg-paper)"/>`);
          labelsLayer.push(`<text x="${fx + 16}" y="${g2y}" fill="var(--muted)" font-size="11" font-family="${MONO}">${esc(item.guard2)}</text>`);
          curY += 28;
        } else {
          curY += 12;
        }
        for (const s of item.region2Steps) {
          curY += emitMessage(s, curY);
        }
      }

      const fh = curY - fy - 4;
      // Fragment 外框畫在 zonesLayer（先於 arrows & labels），Tab 標籤放 labelsLayer
      zonesLayer.unshift(`<rect x="${fx}" y="${fy}" width="${fw}" height="${fh}" rx="6" fill="var(--raised)" fill-opacity="0.32" stroke="var(--rule-strong)" stroke-width="1"/>`);
      labelsLayer.push(`<rect x="${fx}" y="${fy}" width="${tabW}" height="18" rx="2" fill="var(--svg-paper)" stroke="var(--rule-strong)" stroke-width="1"/>`);
      labelsLayer.push(`<text x="${fx + tabW / 2}" y="${fy + 13}" fill="var(--muted)" font-size="10" font-weight="600" font-family="${MONO}" text-anchor="middle">${esc(item.kind)}</text>`);
      curY += 16;
    }
  }

  const totalH = Math.ceil((curY + 24) / 4) * 4;
  const lifelineStart = actorY + actorH;
  const lifelineEnd = totalH - 20;

  // 繪製 Lifelines（不帶 marker，不碰任何後續節點框因為起點就是 actorY + actorH）
  for (let i = 0; i < n; i += 1) {
    lifelinesLayer.push(`<line x1="${centers[i]}" y1="${lifelineStart}" x2="${centers[i]}" y2="${lifelineEnd}" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>`);
    // 細長激活示意條 (w=8, <60 不影響節點判定)
    activationsLayer.push(`<rect x="${centers[i] - 4}" y="${lifelineStart + 12}" width="8" height="${lifelineEnd - lifelineStart - 24}" rx="2" fill="var(--raised)" stroke="var(--rule-strong)" stroke-width="0.8"/>`);
  }

  // 最後畫頂部 Actor 節點框（Z-order 在最上層）
  for (let i = 0; i < n; i += 1) {
    const a = actors[i];
    nodesLayer.push(drawNode(centers[i] - actorW / 2, actorY, actorW, actorH, a.label, a.sub, { accent: Boolean(a.accent) }));
  }

  const body = [
    ...zonesLayer,
    ...lifelinesLayer,
    ...activationsLayer,
    ...arrowsLayer,
    ...labelsLayer,
    ...nodesLayer,
  ].join('\n  ');

  return svgWrap(id, width, totalH, title, desc, body);
}

// =========================================================================
// 01: 系統全景與 10 容器服務拓撲（Architecture，嚴格正交折線 + <=9 節點/邊界分層）
// =========================================================================
function build01Topology() {
  const id = 'd01';
  const W = 920;
  const H = 664;
  const zones = [];
  const arrows = [];
  const labels = [];
  const nodes = [];

  // Layer 1 (Top): 呼叫端 (y: 24..72)
  nodes.push(drawNode(148, 24, 224, 48, '會員瀏覽器 / 原生 App', 'User-Facing Client'));
  nodes.push(drawNode(544, 24, 224, 48, '外部夥伴後端服務', 'S2S / M2M Client'));

  // Layer 2 (Edge Zone): 4 前端 / 授權中心入口 (y: 112..236)
  zones.push(drawZone(36, 112, 848, 124, '對外入口與 Nginx 同源代理層'));
  nodes.push(drawNode(56, 152, 180, 56, 'member-web', ':8080 (Vue 3)'));
  nodes.push(drawNode(264, 152, 184, 56, 'identity-api (OAuth)', ':8091 OpenIddict', { accent: true }));
  nodes.push(drawNode(476, 152, 180, 56, 'developer-web', ':8092 (Vue 3)'));
  nodes.push(drawNode(684, 152, 180, 56, 'admin-web', ':8093 (Vue 3)'));

  // Layer 3 (Core Zone): 拆為左右兩區，中間留通道給 OAuth 端點垂直向下存取 dp-keys / auth-keys (y: 268..384)
  zones.push(drawZone(36, 268, 220, 116, '會員中心後端'));
  nodes.push(drawNode(56, 308, 180, 56, 'identity-api', '.NET 10 + DualScheme'));

  zones.push(drawZone(456, 268, 428, 116, '開發者與管理員後端'));
  nodes.push(drawNode(476, 308, 180, 56, 'developer-api', '.NET 10 + HMAC'));
  nodes.push(drawNode(684, 308, 180, 56, 'admin-api', '.NET 10 + Breaker'));

  // Layer 4 (Infra Zone): y: 444..564 (留 y=388..440 共 52px 乾淨走廊)
  zones.push(drawZone(36, 444, 848, 196, '共享資料庫、持久化金鑰、通知閘道與員工目錄'));
  nodes.push(drawNode(56, 484, 188, 56, 'Mailpit / SMSpit', 'SMTP :1025 | HTTP :8026', { dashed: true }));
  nodes.push(drawNode(276, 484, 176, 56, 'dp-keys 共享金鑰環', 'DataProtection Vol', { accent: true }));
  nodes.push(drawNode(484, 484, 176, 56, 'auth-keys 私鑰', 'RS256 Signing PEM'));
  nodes.push(drawNode(692, 484, 172, 56, 'postgres :5432', 'PostgreSQL 16 + Trigger'));

  nodes.push(drawNode(72, 564, 172, 56, 'openldap 員工目錄', 'LDAPS :636'));

  const conn = (d, opts = {}) => {
    const stroke = opts.accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
    const sw = opts.accent ? '1.6' : '1.2';
    const dash = opts.dashed ? ' stroke-dasharray="4,3"' : '';
    const mk = opts.accent ? `url(#${id}-arrow-accent)` : `url(#${id}-arrow)`;
    arrows.push(`<path d="${d}" fill="none" stroke="${stroke}" stroke-width="${sw}"${dash} marker-end="${mk}"/>`);
  };

  // Top -> Edge
  conn('M 200,72 V 92 Q 200,100 192,100 H 152 Q 144,100 144,108 V 152');
  labels.push(arrowLabel(144, 96, 'SSO Cookie'));
  conn('M 332,72 V 152', { accent: true });
  labels.push(arrowLabel(332, 96, 'PKCE / 302', true));
  conn('M 604,72 V 88 Q 604,96 596,96 H 396 Q 388,96 388,104 V 152', { dashed: true });
  labels.push(arrowLabel(492, 92, 'client_credentials'));
  conn('M 684,72 V 92 Q 684,100 676,100 H 576 Q 568,100 568,108 V 152');
  labels.push(arrowLabel(648, 96, 'API Key + HMAC'));

  // Edge -> Core
  conn('M 144,208 V 308');
  conn('M 236,180 H 264');
  conn('M 564,208 V 308');
  conn('M 772,208 V 308');

  // 中央走廊與 y=396/408/420/432 分層走線（完全錯開 >=12px，離 Zone >=12px）
  conn('M 340,208 V 484', { accent: true });
  labels.push(arrowLabel(340, 336, 'SSO Cookie 解密', true));

  conn('M 424,208 V 404 Q 424,412 432,412 H 524 Q 532,412 532,420 V 484');
  labels.push(arrowLabel(484, 408, 'RS256 簽章'));

  // identity-api -> Mailpit/SMSpit, dp-keys, postgres
  conn('M 124,364 V 484', { dashed: true });
  labels.push(arrowLabel(124, 420, 'Outbox SMTP/SMS'));

  conn('M 184,364 V 388 Q 184,396 192,396 H 304 Q 312,396 312,404 V 484', { accent: true });
  conn('M 216,364 V 420 Q 216,428 224,428 H 712 Q 720,428 720,436 V 484');

  // identity-api -> openldap（走最左側，避開 Mailpit/SMSpit）
  conn('M 56,336 H 30 Q 22,336 22,344 V 584 Q 22,592 30,592 H 72');

  // developer-api -> dp-keys & postgres
  conn('M 516,364 V 388 Q 516,396 508,396 H 404 Q 396,396 396,404 V 484', { dashed: true });
  conn('M 616,364 V 396 Q 616,404 624,404 H 740 Q 748,404 748,412 V 484');

  // admin-api -> postgres
  conn('M 776,364 V 484');

  const body = [...zones, ...arrows, ...labels, ...nodes].join('\n  ');
  return svgWrap(id, W, H, '系統全景與 10 容器服務拓撲', '展示前端入口、.NET 10 微服務與 PostgreSQL、dp-keys、Mailpit/SMSpit、openldap 邊界', body);
}

// =========================================================================
// 02: 會員雙軌註冊與啟用 (Email 驗證 + 手機 SMS OTP)
// =========================================================================
function build02Registration() {
  return buildSequenceDiagram({
    id: 'd02',
    width: 920,
    title: '會員雙軌註冊與啟用流程',
    desc: '包含 Email Outbox 派發啟用與手機 SMS OTP 60 秒冷卻驗證',
    actors: [
      { label: '自然人會員', sub: 'member-web' },
      { label: 'identity-api', sub: '.NET 10', accent: true },
      { label: 'PostgreSQL', sub: 'Outbox / OTP' },
      { label: 'Mailpit / SMTP', sub: ':1025 / :8025' },
      { label: 'SMSpit / 三竹', sub: ':8026 Mitake' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 1, label: 'POST /api/v1/auth/register (僅 Email)', kind: 'sync' },
      { type: 'msg', from: 1, to: 2, label: '交易寫入 RegistrationToken + OutboxMessage', kind: 'sync' },
      { type: 'msg', from: 1, to: 0, label: '200 OK (固定訊息，不洩漏狀態)', kind: 'return' },
      {
        type: 'fragment',
        kind: 'LOOP',
        guard: '[EmailDispatchWorker 非同步派發]',
        region1Steps: [
          { type: 'msg', from: 1, to: 2, label: '撈取待寄 OutboxMessage', kind: 'sync' },
          { type: 'msg', from: 1, to: 3, label: 'SMTP 寄出完成註冊連結', kind: 'async' },
        ],
      },
      { type: 'msg', from: 0, to: 1, label: 'POST /api/v1/auth/register/complete', kind: 'sync' },
      { type: 'msg', from: 1, to: 0, label: '201 Created (建立 Active 會員)', kind: 'accent' },
      {
        type: 'fragment',
        kind: 'OPT',
        guard: '[手機號碼 SMS OTP 驗證 (60s 冷卻 / 5m 效期)]',
        region1Steps: [
          { type: 'msg', from: 0, to: 1, label: 'POST /api/v1/auth/send-sms-otp', kind: 'sync' },
          { type: 'msg', from: 1, to: 4, label: 'Mitake HTTP 發送 6 碼 OTP', kind: 'async' },
          { type: 'msg', from: 0, to: 1, label: 'POST /api/v1/auth/verify-phone (6碼)', kind: 'sync' },
          { type: 'msg', from: 1, to: 0, label: '200 OK (phone_verified = true)', kind: 'return' },
        ],
      },
    ],
  });
}

// =========================================================================
// 03: 雙軌登入、暴力破解退避與密碼重設 (Security Stamp)
// =========================================================================
function build03LockoutAndStamp() {
  return buildSequenceDiagram({
    id: 'd03',
    width: 920,
    title: '雙軌登入、暴力破解退避與 Security Stamp 秒級註銷',
    desc: '展示連續失敗退避與密碼變更後跨裝置即刻踢出',
    actors: [
      { label: '會員裝置 A', sub: 'Primary Browser' },
      { label: '會員裝置 B', sub: 'Old Session' },
      { label: 'identity-api / auth', sub: 'OnValidatePrincipal', accent: true },
      { label: 'PostgreSQL', sub: 'members 表' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 2, label: 'POST /api/v1/auth/login (Email 或手機)', kind: 'sync' },
      {
        type: 'fragment',
        kind: 'ALT',
        guard: '[退避等待中]',
        guard2: '[密碼驗證通過 (Status = Active)]',
        region1Steps: [
          { type: 'msg', from: 2, to: 0, label: '429 (retryAfterSeconds)', kind: 'return' },
        ],
        region2Steps: [
          { type: 'msg', from: 2, to: 0, label: '200 OK + Set-Cookie (Stamp v1)', kind: 'accent' },
        ],
      },
      { type: 'msg', from: 1, to: 2, label: '裝置 B 登入並持有舊 Stamp v1 Cookie', kind: 'sync' },
      { type: 'msg', from: 0, to: 2, label: 'PUT /api/v1/member/password (變更密碼)', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '刷新 SecurityStamp = v2 (裝置 A 重簽)', kind: 'sync' },
      { type: 'msg', from: 1, to: 2, label: '裝置 B 帶 Stamp v1 Cookie 請求資源', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '直查 DB 比對 Stamp (v1 != v2)', kind: 'sync' },
      { type: 'msg', from: 2, to: 1, label: '401 Unauthorized + 立即註銷會話', kind: 'return' },
    ],
  });
}

// =========================================================================
// 04: Silent SSO + OAuth 2.1 PKCE + 5 分鐘加密 Consent Ticket
// =========================================================================
function build04SsoPkceConsent() {
  return buildSequenceDiagram({
    id: 'd04',
    width: 920,
    title: 'Silent SSO、OAuth 2.1 PKCE 與 5 分鐘 Consent Ticket',
    desc: '展示瀏覽器 302 重定向隔離、Consent 範圍縮減與 PKCE S256 換票',
    actors: [
      { label: '會員瀏覽器', sub: 'User Agent' },
      { label: '第三方 / 第一方 App', sub: 'OAuth Client' },
      { label: 'identity-api (OAuth)', sub: ':8091 OpenIddict', accent: true },
      { label: 'member-web', sub: ':8080 Consent UI' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 2, label: 'GET /connect/authorize (PKCE S256)', kind: 'sync' },
      { type: 'msg', from: 2, to: 2, label: 'dp-keys 解密 SSO Cookie + 比對 Stamp', kind: 'sync' },
      {
        type: 'fragment',
        kind: 'OPT',
        guard: '[第三方 Explicit 且尚未授權或欄位待重同意]',
        region1Steps: [
          { type: 'msg', from: 2, to: 0, label: '302 導向 /oauth/consent?consent_id (5m)', kind: 'return' },
          { type: 'msg', from: 0, to: 3, label: 'GET /api/v1/oauth/consent/{id} 顯示欄位與目的', kind: 'sync' },
          { type: 'msg', from: 0, to: 2, label: '原生表單 POST 決策 (必選不可取消 / 選填可取消)', kind: 'sync' },
          { type: 'msg', from: 2, to: 0, label: '302 回 /connect/authorize', kind: 'return' },
        ],
      },
      { type: 'msg', from: 2, to: 1, label: '302 redirect_uri?code=AUTH_CODE (1m)', kind: 'return' },
      { type: 'msg', from: 1, to: 2, label: 'POST /connect/token (code + code_verifier)', kind: 'sync' },
      { type: 'msg', from: 2, to: 1, label: '200 OK (AT 15m RS256 + ID + RT 30d)', kind: 'accent' },
      { type: 'msg', from: 1, to: 2, label: 'GET /connect/userinfo (Bearer AT)', kind: 'sync' },
    ],
  });
}

// =========================================================================
// 05: Refresh Token Rotation (RTR)、重放偵測與主動撤銷
// =========================================================================
function build05RtrRevocation() {
  return buildSequenceDiagram({
    id: 'd05',
    width: 920,
    title: 'Refresh Token 輪替 (RTR)、重放家族撤銷與 RFC 7009',
    desc: '展示 ReuseLeeway=0 偵測舊 Token 重複使用並撤銷全家族授權',
    actors: [
      { label: '合法客戶端', sub: 'OAuth Client' },
      { label: '重放攻擊者', sub: 'Stolen RT1' },
      { label: 'identity-api (OAuth)', sub: 'ReuseLeeway = 0', accent: true },
      { label: 'OpenIddict DB', sub: 'Authorizations' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 2, label: 'POST /connect/token (refresh_token=RT1)', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '作廢 RT1，核發新 RT2 (同家族)', kind: 'sync' },
      { type: 'msg', from: 2, to: 0, label: '200 OK (新 Access Token + RT2)', kind: 'accent' },
      { type: 'msg', from: 1, to: 2, label: '重放已失效的 RT1', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '觸發 Family Revocation：撤銷家族全 Token', kind: 'sync' },
      { type: 'msg', from: 2, to: 1, label: '400 invalid_grant', kind: 'return' },
      { type: 'msg', from: 0, to: 2, label: '後續使用 RT2 亦遭拒 (強制重登)', kind: 'sync' },
      { type: 'msg', from: 0, to: 2, label: 'POST /connect/revocation (RFC 7009 主動撤銷)', kind: 'sync' },
    ],
  });
}

// =========================================================================
// 06: Native App、identity-api 雙軌鑑權與 Write-Once 屬性補填
// =========================================================================
function build06DualScheme() {
  return buildSequenceDiagram({
    id: 'd06',
    width: 920,
    title: 'Native App 雙軌鑑權與 Write-Once 屬性增量補填',
    desc: '展示 DualScheme 分流、生日欄位 Write-Once 409 防弊與 FirstPartyOnly 403 隔離',
    actors: [
      { label: '原生 App / 活動站', sub: 'Bearer JWT' },
      { label: '會員中心 Web', sub: 'Session Cookie' },
      { label: 'identity-api', sub: 'DualScheme', accent: true },
      { label: 'PostgreSQL', sub: 'members 表' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 2, label: 'GET /api/v1/member/profile (Bearer JWT)', kind: 'sync' },
      { type: 'msg', from: 2, to: 0, label: '200 OK (JWKS 離線驗簽通過)', kind: 'accent' },
      { type: 'msg', from: 0, to: 2, label: 'PATCH /api/v1/member/profile (補填生日)', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '首次為空寫入；若已有值則保護不覆寫', kind: 'sync' },
      { type: 'msg', from: 2, to: 0, label: '200 OK (首次) / 409 Conflict (重覆修改)', kind: 'return' },
      { type: 'msg', from: 0, to: 2, label: 'PUT /api/v1/member/password (Bearer JWT)', kind: 'sync' },
      { type: 'msg', from: 2, to: 0, label: '403 Forbidden (FirstPartyOnly 禁止)', kind: 'return' },
      { type: 'msg', from: 1, to: 2, label: 'DELETE /api/v1/member/connected-apps/{id}', kind: 'sync' },
    ],
  });
}

// =========================================================================
// 07: 開發者後台應用管理與 OAuth 雙金鑰平滑輪替
// =========================================================================
function build07DevPortal() {
  return buildSequenceDiagram({
    id: 'd07',
    width: 920,
    title: '開發者後台 Dogfooding、雙 Secret 輪替與 API Key 發行',
    desc: '展示 Application Ownership 隔離、最多 2 組有效 Secret 平滑過渡與 ak_live_ 單次顯示',
    actors: [
      { label: '開發者', sub: 'developer-web' },
      { label: 'identity-api (OAuth)', sub: ':8091', accent: true },
      { label: 'developer-api', sub: 'Ownership' },
      { label: 'PostgreSQL', sub: 'Applications' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 1, label: 'PKCE 授權 (scope: developer_api)', kind: 'sync' },
      { type: 'msg', from: 1, to: 0, label: '取得 developer_api Access Token (僅存記憶體)', kind: 'return' },
      { type: 'msg', from: 0, to: 2, label: 'POST /api/v1/applications (建立專案)', kind: 'sync' },
      { type: 'msg', from: 2, to: 3, label: '綁定 OwnerMemberId = sub (PendingReview)', kind: 'sync' },
      { type: 'msg', from: 0, to: 2, label: 'POST .../oauth-client/secrets (發行 Secret #1 & #2)', kind: 'sync' },
      { type: 'msg', from: 2, to: 0, label: '201 Created (兩組並存平滑輪替, cs_ 僅顯示一次)', kind: 'accent' },
      { type: 'msg', from: 0, to: 2, label: 'DELETE .../secrets/{secret1Id} (廢止舊密鑰)', kind: 'sync' },
      { type: 'msg', from: 0, to: 2, label: 'POST .../api-keys (發行 ak_live_ + as_ 加密存庫)', kind: 'sync' },
    ],
  });
}

// =========================================================================
// 08: S2S / M2M 雙模式驗證 (Client Credentials vs HMAC-SHA256)
// =========================================================================
function build08S2sHmac() {
  return buildSequenceDiagram({
    id: 'd08',
    width: 920,
    title: '無固定 IP 伺服器對伺服器 (S2S / M2M) 雙模式驗證',
    desc: '對比 OAuth 2.1 Client Credentials 換票與 API Key + HMAC-SHA256 防重放請求簽章',
    actors: [
      { label: '夥伴後端服務', sub: 'M2M / Serverless' },
      { label: 'identity-api (OAuth)', sub: 'Client Credentials' },
      { label: 'developer-api', sub: 'HMAC Middleware', accent: true },
    ],
    steps: [
      {
        type: 'fragment',
        kind: 'OPT',
        guard: '[模式 A：OAuth 2.1 Client Credentials Grant]',
        region1Steps: [
          { type: 'msg', from: 0, to: 1, label: 'POST /connect/token (client_id + client_secret)', kind: 'sync' },
          { type: 'msg', from: 1, to: 0, label: '200 OK (15m AT, sub=client_id, 禁 openid)', kind: 'return' },
        ],
      },
      {
        type: 'fragment',
        kind: 'OPT',
        guard: '[模式 B：無固定 IP API Key + HMAC-SHA256 請求簽章]',
        region1Steps: [
          { type: 'msg', from: 0, to: 0, label: 'HMAC_SHA256(as_, METHOD\\nPATH\\nTS\\nSHA256(BODY))', kind: 'sync' },
          { type: 'msg', from: 0, to: 2, label: 'POST /api/v1/m2m/echo (X-Api-Key, X-Timestamp, X-Signature)', kind: 'sync' },
          { type: 'msg', from: 2, to: 2, label: '時差 ±5m + FixedTimeEquals 防時序比對', kind: 'sync' },
          { type: 'msg', from: 2, to: 0, label: '200 OK { clientId, apiKeyId, scopes } / 401', kind: 'accent' },
        ],
      },
    ],
  });
}

// 註：09-admin-status-state-machine.svg（四狀態）已改由 scripts/generate-state-diagrams.mjs 統一生成

// =========================================================================
// 10: 管理員一鍵緊急斷路器與不可篡改稽核日誌
// =========================================================================
function build10BreakerAudit() {
  return buildSequenceDiagram({
    id: 'd10',
    width: 920,
    title: '一鍵緊急斷路器與不可篡改 Audit Log',
    desc: '展示單一 ACID 交易鎖定並作廢全部憑證，及 PostgreSQL Trigger 防篡改保護',
    actors: [
      { label: '平台管理員', sub: 'role = admin' },
      { label: 'admin-web', sub: ':8093 (admin_api)' },
      { label: 'admin-api', sub: 'StatusService', accent: true },
      { label: 'PostgreSQL', sub: 'audit_logs Trigger' },
    ],
    steps: [
      { type: 'msg', from: 0, to: 1, label: '填寫停用原因送出斷路請求', kind: 'sync' },
      { type: 'msg', from: 1, to: 2, label: 'PUT /api/v1/admin/applications/{id}/status', kind: 'sync' },
      {
        type: 'fragment',
        kind: 'LOOP',
        guard: '[單一 ACID 交易內執行整批斷路]',
        region1Steps: [
          { type: 'msg', from: 2, to: 3, label: '1. 列級鎖定並改為 Suspended + 標記 Client', kind: 'sync' },
          { type: 'msg', from: 2, to: 3, label: '2. 整批撤銷全部 API Keys / Authorizations / Tokens', kind: 'sync' },
          { type: 'msg', from: 2, to: 3, label: '3. 寫入 audit_logs (含原狀態、原因、真實 IP)', kind: 'sync' },
        ],
      },
      { type: 'msg', from: 2, to: 1, label: '200 OK { circuitBreaker: 作廢統計數 }', kind: 'accent' },
      { type: 'msg', from: 2, to: 3, label: '任何 UPDATE / DELETE / TRUNCATE 嘗試', kind: 'async' },
      { type: 'msg', from: 3, to: 2, label: 'PostgreSQL Trigger 立即拒絕並拋錯', kind: 'return' },
    ],
  });
}

const files = [
  ['01-system-topology.svg', build01Topology()],
  ['02-member-registration-otp.svg', build02Registration()],
  ['03-login-lockout-security-stamp.svg', build03LockoutAndStamp()],
  ['04-silent-sso-oauth-pkce-consent.svg', build04SsoPkceConsent()],
  ['05-rtr-family-revocation.svg', build05RtrRevocation()],
  ['06-native-app-dual-scheme.svg', build06DualScheme()],
  ['07-developer-portal-dual-secret.svg', build07DevPortal()],
  ['08-s2s-m2m-hmac.svg', build08S2sHmac()],
  ['10-admin-circuit-breaker-audit.svg', build10BreakerAudit()],
];

for (const [name, content] of files) {
  fs.writeFileSync(path.join(OUT_DIR, name), content, 'utf8');
  console.log('Generated:', name);
}
