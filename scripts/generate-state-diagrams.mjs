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

function measureTextPx(str, fontSize) {
  let units = 0;
  for (const ch of String(str)) {
    const code = ch.codePointAt(0);
    if (
      (code >= 0x2e80 && code <= 0x9fff) ||
      (code >= 0xf900 && code <= 0xfaff) ||
      (code >= 0xff00 && code <= 0xffef) ||
      (code >= 0x3000 && code <= 0x303f)
    ) {
      units += 1.04;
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

// 標籤遮罩高度 14px，符合 verify_geometry.py MASK_MAX_H=14，在 nodes 之前繪製
function arrowLabel(x, y, text, accent = false) {
  const isAscii = /^[\x20-\x7e]+$/.test(text);
  const fontSize = isAscii ? 10 : 12;
  const w = Math.max(24, Math.min(200, measureTextPx(text, fontSize)));
  const h = 14;
  const rx = Math.round(x - w / 2);
  const ry = y - 11;
  const fill = accent ? 'var(--svg-accent)' : 'var(--ink2)';
  const ff = isAscii ? MONO : SANS;
  return `<rect x="${rx}" y="${ry}" width="${w}" height="${h}" rx="2" fill="var(--svg-paper)"/>
  <text x="${x}" y="${y}" fill="${fill}" font-size="${fontSize}" font-weight="500" font-family="${ff}" text-anchor="middle">${esc(text)}</text>`;
}

function drawZone(x, y, w, h, eyebrow) {
  const ew = Math.min(w - 24, Math.max(48, measureTextPx(eyebrow, 10) + 6));
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="8" fill="var(--raised)" fill-opacity="0.45" stroke="var(--rule-strong)" stroke-width="1" stroke-dasharray="4,3"/>
  <rect x="${x + 12}" y="${y + 4}" width="${ew}" height="14" rx="2" fill="var(--svg-paper)"/>
  <text x="${x + 18}" y="${y + 15}" fill="var(--muted)" font-size="10" font-weight="600" font-family="${SANS}" text-anchor="start">${esc(eyebrow)}</text>`;
}

function drawNoteBar(x, y, w, h, text) {
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="6" fill="var(--raised)" stroke="var(--rule)" stroke-width="1"/>
  <text x="${x + 12}" y="${y + Math.round(h * 0.65)}" fill="var(--ink2)" font-size="11" font-weight="500" font-family="${SANS}" text-anchor="start">${esc(text)}</text>`;
}

function drawStartDot(cx, cy, label = '') {
  const lbl = label
    ? `<text x="${cx}" y="${cy + 20}" fill="var(--muted)" font-size="10" font-family="${SANS}" text-anchor="middle">${esc(label)}</text>`
    : '';
  return `<circle cx="${cx}" cy="${cy}" r="6" fill="var(--ink)"/>
  ${lbl}`;
}

function drawNode(x, y, w, h, title, sub = '', { accent = false, dashed = false } = {}) {
  const fill = accent ? 'var(--svg-accent-fill)' : 'var(--svg-node)';
  const stroke = accent ? 'var(--svg-accent)' : 'var(--svg-stroke)';
  const sw = accent ? '1.6' : '1.2';
  const dash = dashed ? ' stroke-dasharray="4,3"' : '';
  const titleColor = accent ? 'var(--svg-accent)' : 'var(--ink)';
  const titleY = sub ? y + Math.round(h * 0.43) : y + Math.round(h * 0.56);
  const subEl = sub
    ? `<text x="${x + w / 2}" y="${y + Math.round(h * 0.74)}" fill="var(--muted)" font-size="10" font-family="${MONO}" text-anchor="middle">${esc(sub)}</text>`
    : '';
  return `<rect x="${x}" y="${y}" width="${w}" height="${h}" rx="8" fill="var(--svg-paper)"/>
  <rect x="${x}" y="${y}" width="${w}" height="${h}" rx="8" fill="${fill}" stroke="${stroke}" stroke-width="${sw}"${dash}/>
  <text x="${x + w / 2}" y="${titleY}" fill="${titleColor}" font-size="12" font-weight="600" font-family="${SANS}" text-anchor="middle">${esc(title)}</text>
  ${subEl}`;
}

// =========================================================================
// SM-01: 會員帳號生命週期與登入防暴力破解 (MemberStatus & LoginBackoff)
// =========================================================================
function genSm01() {
  const id = 'sm01';
  const zones = [
    drawZone(24, 20, 872, 200, '會員帳號生命週期 (MemberStatus · members)'),
    drawZone(24, 236, 872, 240, '登入退避與停用 (LoginBackoffPolicy · 累計 100 次停用)'),
    drawNoteBar(380, 174, 500, 32, '註：停權／復權僅限 Active ⇄ Suspended；Pending 不可停權；停權連帶斷路 Active 應用'),
  ].join('\n  ');

  const arrows = [
    // Zone 1
    `<path d="M 54,116 H 176" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 220,90 V 64 Q 220,56 228,56 H 276 Q 284,56 284,64 V 90" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 328,116 H 448" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 48,122 V 162 Q 48,170 56,170 H 352 Q 360,170 360,162 V 142" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" stroke-dasharray="4,3" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 604,104 H 724" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 724,128 H 604" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,

    // Zone 2 (整體下移 16px，徹底遠離 y=240..254 的 Zone eyebrow)
    `<path d="M 232,334 H 376" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 456,308 V 290 Q 456,282 448,282 H 150 Q 142,282 142,290 V 308" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 556,334 H 696" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 420,360 V 402" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 512,402 V 360" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 786,360 V 456 Q 786,464 778,464 H 150 Q 142,464 142,456 V 360" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(115, 108, '舊版存量狀態'),
    arrowLabel(252, 50, '重新申請註冊 (不改原資料)'),
    arrowLabel(388, 108, 'register/complete'),
    arrowLabel(204, 186, '完成註冊 / 初始設定'),
    arrowLabel(664, 96, 'suspensions', true),
    arrowLabel(664, 144, 'reinstatements'),

    arrowLabel(304, 326, '驗證失敗'),
    arrowLabel(299, 276, '登入成功 (歸零)'),
    arrowLabel(626, 326, '累計 100 次 (403)', true),
    arrowLabel(354, 384, '第 4 次起'),
    arrowLabel(568, 384, '等待期滿'),
    arrowLabel(664, 456, '重設密碼解除停用'),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 116),
    drawNode(176, 90, 152, 52, 'Pending', 'Status = 0 · 存量待驗信'),
    drawNode(448, 90, 156, 52, 'Active', 'Status = 1 · 可登入'),
    drawNode(724, 90, 156, 52, 'Suspended', 'Status = 2 · 已停權', { accent: true }),

    drawNode(52, 308, 180, 52, 'Normal', '無累計'),
    drawNode(376, 308, 180, 52, 'Counting', '帳號＋IP 與帳號累計'),
    drawNode(696, 308, 180, 52, 'Disabled', '密碼登入停用 · HTTP 403', { accent: true }),
    drawNode(376, 402, 180, 52, 'Waiting', '5s / 30s / 5m · HTTP 429'),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    492,
    '會員帳號生命週期與登入退避狀態機',
    '上區為 MemberStatus 狀態轉換，下區為 LoginBackoffPolicy 的退避、累計停用與重設密碼解除',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-02: OAuth Client Secret 雙金鑰平滑輪替
// =========================================================================
function genSm02() {
  const id = 'sm02';
  const zones = [
    drawNoteBar(36, 268, 848, 36, '前置與清除規則：需 ApplicationStatus == Active、Confidential 且未過期上限 < 2；若轉為 Public 則整批清除 client_secrets'),
  ].join('\n  ');

  const arrows = [
    `<path d="M 42,128 H 212" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 368,128 H 520" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 684,114 H 704 Q 712,114 712,106 V 76 Q 712,68 720,68 H 756" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 684,142 H 704 Q 712,142 712,150 V 180 Q 712,188 720,188 H 756" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 290,156 V 224 Q 290,232 298,232 H 816 Q 824,232 824,224 V 216" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(127, 118, 'POST secrets (<2 把)'),
    arrowLabel(444, 118, '發行新金鑰 (設 24h)'),
    arrowLabel(698, 48, '逾 ExpiresAt'),
    arrowLabel(692, 206, 'DELETE 主動撤銷', true),
    arrowLabel(554, 248, 'DELETE secrets/{secretId} 立即作廢 (不可逆)', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(36, 128),
    drawNode(212, 100, 156, 56, 'Active', 'Revoked=null, Exp=null'),
    drawNode(520, 100, 164, 56, 'Expiring (24h)', '新舊金鑰並存寬限期'),
    drawNode(756, 40, 136, 56, 'Expired', 'ExpiresAt <= now'),
    drawNode(756, 160, 136, 56, 'Revoked', 'RevokedAt != null', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    324,
    'OAuth Client Secret 雙金鑰平滑輪替狀態機',
    '發行新密鑰時舊 Active 自動轉為 Expiring (24 小時寬限期)，可雙軌並存驗證或手動提前撤銷為 Revoked',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-03: S2S API Key 生命週期
// =========================================================================
function genSm03() {
  const id = 'sm03';
  const zones = [
    drawNoteBar(36, 268, 848, 36, 'M2M HMAC 驗簽雙重條件：不僅 API Key 須為 Active，所屬 DeveloperApplication.Status 亦須為 Active（X-Timestamp 容許 ±5 分鐘）'),
  ].join('\n  ');

  const arrows = [
    `<path d="M 42,128 H 216" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 384,114 H 440 Q 448,114 448,106 V 78 Q 448,70 456,70 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 384,142 H 440 Q 448,142 448,150 V 176 Q 448,184 456,184 H 644" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 300,156 V 224 Q 300,232 308,232 H 732 Q 740,232 740,224 V 214" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(129, 118, 'POST api-keys (App=Active)'),
    arrowLabel(544, 58, '逾 ExpiresAt (可選填效期)'),
    arrowLabel(544, 174, 'DELETE api-keys/{keyId}', true),
    arrowLabel(520, 248, '管理員緊急斷路 TripAsync (單交易整批撤銷)', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(36, 128),
    drawNode(216, 100, 168, 56, 'Active', 'RevokedAt=null & 未過期'),
    drawNode(644, 42, 200, 56, 'Expired', 'ExpiresAt <= now'),
    drawNode(644, 158, 200, 56, 'Revoked', 'RevokedAt != null (不可逆)', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    324,
    'S2S API Key 生命週期狀態機',
    'API Key 於 Application 為 Active 時發行，可依選填效期自然 Expired，或由開發者單筆刪除／管理員斷路整批 Revoked',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-04 & 09-admin-status-state-machine: 應用專案與審核申請單 (fcaf367 四狀態)
// =========================================================================
function genApplicationReviewSvg(id) {
  const zones = [
    drawNoteBar(28, 372, 864, 34, '防呆與鎖定規則：PendingReview 鎖定開發者編輯 (409)；管理員不可設回 PendingReview (400) 或直切 Rejected (409)'),
  ].join('\n  ');

  const arrows = [
    // Start -> PendingReview
    `<path d="M 54,180 H 184" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    // PendingReview -> Active (top -> left)
    `<path d="M 272,152 V 78 Q 272,70 280,70 H 560" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    // PendingReview -> Rejected (left vertical down)
    `<path d="M 224,208 V 296" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    // Rejected -> PendingReview (right vertical up)
    `<path d="M 320,296 V 208" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    // PendingReview -> Suspended (right -> orthogonal -> left)
    `<path d="M 360,180 H 500 Q 508,180 508,188 V 280 Q 508,288 516,288 H 560" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,
    // Suspended -> Active (dashed up, left column between the two)
    `<path d="M 616,260 V 98" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" stroke-dasharray="4,3" marker-end="url(#${id}-arrow)"/>`,
    // Active -> Suspended (accent down, right column)
    `<path d="M 712,98 V 260" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(119, 170, 'POST applications'),
    arrowLabel(404, 58, '核准 approve (擁有者須 Active)'),
    arrowLabel(116, 258, '退件 reject (Reason +信)'),
    arrowLabel(392, 258, 'POST resubmit'),
    arrowLabel(468, 170, '直接停用 suspend (斷路)', true),
    arrowLabel(616, 224, 'activate (擁有者須 Active)'),
    arrowLabel(808, 184, '緊急斷路 suspend (全作廢)', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 180),
    drawNode(184, 152, 176, 56, 'PendingReview', 'pending_approval=true'),
    drawNode(560, 42, 200, 56, 'Active', '可發 Secret / API Key'),
    drawNode(184, 296, 176, 56, 'Rejected', '可編輯重送 · 不可發金鑰'),
    drawNode(560, 260, 212, 56, 'Suspended', 'suspended=true · 憑證全作廢', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    424,
    '應用專案與審核申請單四狀態機（對齊 fcaf367）',
    '開發者建立應用進入 PendingReview，管理員可核准為 Active、退件為 Rejected（待開發者 resubmit）或觸發緊急斷路為 Suspended',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-05: OAuth Token & Authorization (RTR 重放偵測與家族撤銷)
// =========================================================================
function genSm05() {
  const id = 'sm05';
  const zones = [
    drawZone(24, 20, 872, 216, 'OpenIddict Token (openiddict_tokens · AuthCode 1m / RT 30d · AccessToken 無狀態不寫表)'),
    drawZone(24, 264, 872, 152, 'OpenIddict Authorization 授權紀錄 (openiddict_authorizations · AdHoc / Permanent)'),
  ].join('\n  ');

  const arrows = [
    // Zone 1: valid(x=176..324, y=102..156), redeemed(x=464..624, y=54..104), expired(x=464..624, y=164..214), revoked(x=692..860, y=164..218)
    `<path d="M 54,129 H 176" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 324,114 H 380 Q 388,114 388,106 V 87 Q 388,79 396,79 H 464" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 324,144 H 380 Q 388,144 388,152 V 181 Q 388,189 396,189 H 464" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 324,129 H 660 Q 668,129 668,137 V 170 Q 668,178 676,178 H 692" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,
    // 重用偵測 -> Token.revoked & Authorization.revoked (經 x=880 右側走廊繞過 Token.revoked)
    `<path d="M 624,88 H 772 Q 780,88 780,96 V 164" fill="none" stroke="var(--svg-accent)" stroke-width="1.5" stroke-dasharray="4,3" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 624,72 H 872 Q 880,72 880,80 V 280 Q 880,288 872,288 H 788 Q 780,288 780,296 V 322" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" stroke-dasharray="4,3" marker-end="url(#${id}-arrow-accent)"/>`,

    // Zone 2: valid(x=180..376, y=322..376), revoked(x=664..876, y=322..376)
    `<path d="M 54,349 H 180" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 376,349 H 664" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(115, 119, '簽發 Code / RT'),
    arrowLabel(392, 64, '換票 / RTR 輪替'),
    arrowLabel(384, 206, '逾 expiration_date'),
    arrowLabel(524, 125, '撤銷 / 改密 / 帳號管理 / 斷路', true),
    arrowLabel(732, 125, '同家族 valid 全撤', true),
    arrowLabel(748, 254, '重用已兌換 RT (ReuseLeeway=0)', true),
    arrowLabel(117, 339, 'Implicit / Consent'),
    arrowLabel(520, 339, 'RTR / 解除連結 / 停權等 / 斷路', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 129),
    drawNode(176, 102, 148, 54, 'valid', 'status = "valid"'),
    drawNode(464, 54, 160, 50, 'redeemed', '已消耗 / 已輪替'),
    drawNode(464, 164, 160, 50, 'expired', '自然逾期失效'),
    drawNode(692, 164, 168, 54, 'revoked', '已撤銷作廢', { accent: true }),

    drawStartDot(48, 349),
    drawNode(180, 322, 196, 54, 'valid (Auth)', 'AdHoc / Permanent'),
    drawNode(664, 322, 212, 54, 'revoked (Auth)', '家族所有 Token 同失效', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    436,
    'OAuth Token 與 Authorization 家族連動狀態機',
    'OpenIddict Token 與 Authorization 生命週期，呈現 Refresh Token 輪替為 redeemed 後若遭重放將跨區觸發整個授權家族 revoked',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-06: 一次性驗證憑證 (VerificationToken & SmsOtp)
// =========================================================================
function genSm06() {
  const id = 'sm06';
  const zones = [
    drawZone(24, 20, 872, 192, 'Email 驗證 / 密碼重設權杖 (VerificationToken · 驗證 24h / 重設 15m · 60s 冷卻)'),
    drawZone(24, 228, 872, 216, '簡訊驗證碼 (SmsOtp · 效期 5m / 錯誤上限 5 次 · 目前僅開放 PhoneVerification)'),
  ].join('\n  ');

  const arrows = [
    // Zone 1
    `<path d="M 42,116 H 216" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 376,104 H 428 Q 436,104 436,96 V 80 Q 436,72 444,72 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 376,128 H 428 Q 436,128 436,136 V 162 Q 436,170 444,170 H 644" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,

    // Zone 2
    `<path d="M 42,344 H 216" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 268,316 V 284 Q 268,276 276,276 H 324 Q 332,276 332,284 V 316" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 384,330 H 428 Q 436,330 436,322 V 292 Q 436,284 444,284 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 384,344 H 644" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 384,358 H 428 Q 436,358 436,366 V 396 Q 436,404 444,404 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(128, 108, '註冊 / 重設 (作廢舊碼)'),
    arrowLabel(528, 56, 'register/complete / reset / 重發取代'),
    arrowLabel(528, 186, '逾 24h / 15m (410 Gone)', true),

    arrowLabel(122, 336, 'send-sms-otp (60s 冷卻)'),
    arrowLabel(300, 268, '驗證碼錯誤 Attempts++ (<5)'),
    arrowLabel(528, 268, 'verify-phone 成功 / 重發取代'),
    arrowLabel(528, 338, '錯滿 5 次鎖死 (400)', true),
    arrowLabel(528, 420, '逾 5 分鐘 (400)'),
  ].join('\n  ');

  const nodes = [
    drawStartDot(36, 116),
    drawNode(216, 88, 160, 56, 'Active (Token)', 'UsedAt=null & 未過期'),
    drawNode(644, 46, 224, 52, 'Used / Superseded', 'UsedAt != null (核銷或重發)'),
    drawNode(644, 144, 224, 52, 'Expired (Token)', '410 Gone', { accent: true }),

    drawStartDot(36, 344),
    drawNode(216, 316, 168, 56, 'Active (OTP)', 'Consumed=null, Att<5'),
    drawNode(644, 260, 224, 48, 'Consumed / Superseded', '綁定 phone_verified_at'),
    drawNode(644, 320, 224, 48, 'MaxAttemptsReached', 'Attempts >= 5 (鎖死)', { accent: true }),
    drawNode(644, 380, 224, 48, 'Expired (OTP)', '逾 5 分鐘效期'),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    460,
    '一次性驗證憑證（Email 權杖與簡訊 OTP）狀態機',
    'Email 驗證重設權杖與簡訊 OTP 雙區塊生命週期，含冷卻期、重發取代作廢及 OTP 五次錯誤鎖死防護',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-07: Transactional Outbox 寄信任務生命週期
// =========================================================================
function genSm07() {
  const id = 'sm07';
  const zones = [
    drawZone(24, 20, 872, 288, 'EmailDispatchWorker 非同步寄信狀態機 (輪詢週期 5 秒 · 通知類 35 次／時效類 5 次 · 退避 2^n 秒、上限 1 小時 · 寄信前先存次數)'),
  ].join('\n  ');

  const arrows = [
    `<path d="M 54,136 H 180" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 352,124 H 460 Q 468,124 468,116 V 92 Q 468,84 476,84 H 684" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 266,164 V 196 Q 266,204 274,204 H 436" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 488,232 V 256 Q 488,264 496,264 H 548 Q 556,264 556,256 V 232" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 522,176 V 136 Q 522,128 530,128 H 768 Q 776,128 776,120 V 112" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 608,204 H 704" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(117, 126, '同 DB 交易寫入'),
    arrowLabel(564, 72, '首次寄信成功 (寫 ProcessedAt)'),
    arrowLabel(340, 224, '寄信或寫回失敗'),
    arrowLabel(522, 282, '再失敗 (退避 2^n 秒)'),
    arrowLabel(644, 146, '重試寄信成功'),
    arrowLabel(656, 194, '達次數上限', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 136),
    drawNode(180, 108, 172, 56, 'Pending', 'Retry=0, Attempt=0'),
    drawNode(436, 176, 172, 56, 'Retrying / Backoff', '未完成且次數未達上限'),
    drawNode(684, 56, 188, 56, 'Processed', 'ProcessedAt != null'),
    drawNode(704, 176, 172, 56, 'Exhausted', '任一次數達上限', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    328,
    'Transactional Outbox 寄信任務狀態機',
    '寄信任務隨註冊、忘記密碼或審核結果同交易寫入 outbox_messages，經 EmailDispatchWorker 指數退避重試（通知類 35 次、時效類 5 次），成功轉 Processed 或耗盡轉 Exhausted',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-08: Consent Ticket ＋ 已連結應用授權 (OpenIddict Authorization)
// =========================================================================
function genSm08() {
  const id = 'sm08';
  const zones = [
    drawZone(24, 20, 872, 222, '授權同意票證 (ConsentTicket · Data Protection 加密 + 記憶體 _consumed · 效期 5 分鐘)'),
    drawZone(24, 260, 872, 116, '會員已連結應用授權 (OpenIddict Authorization · Permanent)'),
  ].join('\n  ');

  const arrows = [
    // Zone 1
    `<path d="M 54,134 H 208" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 264,106 V 76 Q 264,68 272,68 H 320 Q 328,68 328,76 V 106" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 380,118 H 428 Q 436,118 436,110 V 78 Q 436,70 444,70 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 380,134 H 644" fill="none" stroke="var(--svg-accent)" stroke-width="1.4" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 380,150 H 428 Q 436,150 436,158 V 190 Q 436,198 444,198 H 644" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,

    // Zone 2
    `<path d="M 54,332 H 208" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 380,332 H 604" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(131, 124, '/connect/authorize'),
    arrowLabel(296, 60, 'GET 讀取不消費'),
    arrowLabel(528, 56, 'POST approve (建 Permanent Auth)'),
    arrowLabel(528, 128, 'POST deny (access_denied)', true),
    arrowLabel(528, 214, '逾 5 分鐘 (Read 回 null · 400)'),

    arrowLabel(131, 322, 'Consent 核准'),
    arrowLabel(492, 322, '撤銷授權與 Token (DELETE)', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 134),
    drawNode(208, 106, 172, 56, 'Issued', '5 分鐘內有效 · 未消費'),
    drawNode(644, 46, 224, 48, 'Consumed (Approved)', 'TryConsume 單次消費'),
    drawNode(644, 110, 224, 48, 'Consumed (Denied)', 'redirect ?error=access_denied', { accent: true }),
    drawNode(644, 174, 224, 48, 'Expired (Ticket)', '逾 5 分鐘失效'),

    drawStartDot(48, 332),
    drawNode(208, 306, 172, 52, 'Valid', 'status = valid'),
    drawNode(604, 306, 236, 52, 'Revoked', 'status = revoked', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    396,
    'Consent Ticket 與已連結應用授權狀態機',
    'Consent Ticket 具有 5 分鐘效期且單次消費，已連結應用為 OpenIddict 永久授權，撤銷時授權與其 Token 一併失效',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-09: 登入會話生命週期 (Session) — 見 ADR 0012
// =========================================================================
function genSm09() {
  const id = 'sm09';
  const zones = drawZone(24, 20, 872, 240, 'Session 登入會話（網頁 Cookie SessionId／Token sid · 滑動 14 天 · 絕對上限 30 天）');

  const arrows = [
    `<path d="M 54,136 H 260" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 330,108 V 80 Q 330,72 338,72 H 382 Q 390,72 390,80 V 108" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 460,124 H 548 Q 556,124 556,116 V 92 Q 556,84 564,84 H 700" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 460,148 H 548 Q 556,148 556,156 V 196 Q 556,204 564,204 H 700" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(157, 126, '登入成功（含第二因子）'),
    arrowLabel(360, 62, '活動／換票：更新 LastSeenAt'),
    arrowLabel(632, 74, '登出／切換帳號等'),
    arrowLabel(626, 194, '閒置或滿期限', true),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 136),
    drawNode(260, 108, 200, 56, 'Active', 'RevokedAt = null'),
    drawNode(700, 56, 172, 56, 'Revoked', 'RevokedAt != null'),
    drawNode(700, 176, 172, 56, 'Expired', '超過滑動或絕對期限', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    280,
    '登入會話 Session 狀態機',
    '登入成功建立 Session 進入 Active，有活動或換票時滑動更新；單機登出、切換帳號、登出所有裝置、改密碼、重設密碼或帳號管理異動轉 Revoked；閒置 14 天或滿 30 天轉 Expired',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-10: 二階段驗證登入挑戰 (Two-Factor Challenge) — 見 ADR 0012
// =========================================================================
function genSm10() {
  const id = 'sm10';
  const zones = drawZone(24, 20, 872, 308, '2FA 登入挑戰（密碼通過後僅發待驗證票證，第二因子通過才建立 Session）');

  const arrows = [
    `<path d="M 54,176 H 260" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 330,148 V 120 Q 330,112 338,112 H 382 Q 390,112 390,120 V 148" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 460,160 H 548 Q 556,160 556,152 V 84 Q 556,76 564,76 H 700" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 460,176 H 700" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 460,192 H 548 Q 556,192 556,200 V 268 Q 556,276 564,276 H 700" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(157, 166, '密碼或社群登入通過'),
    arrowLabel(360, 102, '驗證錯誤：退避與累計'),
    arrowLabel(632, 66, '第二因子正確'),
    arrowLabel(624, 166, '停用 / 換票 / 停權等', true),
    arrowLabel(632, 266, '票證逾時'),
  ].join('\n  ');

  const nodes = [
    drawStartDot(48, 176),
    drawNode(260, 148, 200, 56, 'Challenge Pending', '單次短效票證 · 無登入狀態'),
    drawNode(700, 48, 172, 56, 'Session Issued', '建立 Session'),
    drawNode(700, 148, 172, 56, 'Voided', '票證作廢', { accent: true }),
    drawNode(700, 248, 172, 56, 'Expired', '須重新輸入密碼'),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    348,
    '二階段驗證登入挑戰狀態機',
    '密碼通過後僅發待驗證票證；第二因子正確建立 Session，密碼登入停用、第二步暫停、換發新票、2FA 全解除、停權或員工帳號管理時票證作廢，票證逾時須重新輸入密碼',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

// =========================================================================
// SM-11: 平台角色（管理員與超級管理員 #111、#123）
// =========================================================================
function genSm11() {
  const id = 'sm11';
  const zones = [
    drawNoteBar(28, 264, 864, 34, '每次角色異動：刷新 SecurityStamp、撤銷全部 Session；不能撤銷或降級自己，至少保留一位啟用中的超級管理員'),
  ].join('\n  ');

  const arrows = [
    `<path d="M 40,212 H 80" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 224,204 H 420 V 140" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 444,140 V 224 H 224" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 40,112 H 80" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 224,96 H 388" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 388,128 H 224" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 532,96 H 696" fill="none" stroke="var(--svg-accent)" stroke-width="1.6" marker-end="url(#${id}-arrow-accent)"/>`,
    `<path d="M 696,128 H 532" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
    `<path d="M 152,84 V 44 H 768 V 84" fill="none" stroke="var(--svg-stroke)" stroke-width="1.2" marker-end="url(#${id}-arrow)"/>`,
  ].join('\n  ');

  const labels = [
    arrowLabel(306, 72, '指派 admin.grant'),
    arrowLabel(306, 156, '撤銷 admin.revoke'),
    arrowLabel(614, 72, '升級 / 升版遷移', true),
    arrowLabel(614, 156, '降級 super_admin.revoke'),
    arrowLabel(460, 34, '首次啟動 admin.bootstrap'),
    arrowLabel(322, 196, '指派 admin.grant'),
    arrowLabel(322, 240, '撤銷 LDAP 帳號'),
  ].join('\n  ');

  const nodes = [
    drawStartDot(34, 112),
    drawStartDot(34, 212),
    drawNode(80, 188, 144, 48, 'employee', 'LDAP 員工帳號'),
    drawNode(80, 84, 144, 56, 'member', 'members.role'),
    drawNode(388, 84, 144, 56, 'admin', '審核與稽核'),
    drawNode(696, 84, 144, 56, 'super_admin', '強制 2FA', { accent: true }),
  ].join('\n  ');

  return svgWrap(
    id,
    920,
    318,
    '平台角色狀態機',
    '會員角色依 member、admin、super_admin 逐級升降，LDAP 員工帳號由 employee 指派為 admin、撤銷後回到 employee，第一位超級管理員由啟動權杖建立',
    [zones, arrows, labels, nodes].join('\n  ')
  );
}

const files = [
  ['sm-01-member-account-lockout.svg', genSm01()],
  ['sm-02-client-secret-rotation.svg', genSm02()],
  ['sm-03-api-key-lifecycle.svg', genSm03()],
  ['sm-04-application-review.svg', genApplicationReviewSvg('sm04')],
  ['09-admin-status-state-machine.svg', genApplicationReviewSvg('d09')],
  ['sm-05-oauth-token-authorization.svg', genSm05()],
  ['sm-06-verification-token-sms-otp.svg', genSm06()],
  ['sm-07-outbox-email-dispatch.svg', genSm07()],
  ['sm-08-consent-ticket-member-grant.svg', genSm08()],
  ['sm-09-session-lifecycle.svg', genSm09()],
  ['sm-10-two-factor-challenge.svg', genSm10()],
  ['sm-11-platform-role.svg', genSm11()],
];

for (const [name, content] of files) {
  fs.writeFileSync(path.join(OUT_DIR, name), content, 'utf8');
  console.log(`Generated: ${name}`);
}
