#!/usr/bin/env node
import fs from 'node:fs';
import path from 'node:path';
import { fileURLToPath } from 'node:url';
import * as yaml from 'js-yaml';
import { Marked, Renderer } from 'marked';
import { THEMES, resolveTheme } from './docs-themes.mjs';

const __dirname = path.dirname(fileURLToPath(import.meta.url));
const ROOT_DIR = path.resolve(__dirname, '..');
const DOCS_DIR = path.join(ROOT_DIR, 'docs');
const SPECS_DIR = path.join(DOCS_DIR, 'specs');

const GUIDE_MD_PATH = path.join(DOCS_DIR, 'auth-platform-guide.md');
const STATE_MACHINES_MD_PATH = path.join(DOCS_DIR, 'state-machines.md');
const C4_DIR = path.join(DOCS_DIR, 'architecture');
const INTERACTIVE_DIR = path.join(DOCS_DIR, 'diagrams-interactive');
const C4_FILES = [
  'c4-context.md',
  'c4-containers.md',
  'c4-components-identity-api.md',
  'c4-dynamic-oauth-consent.md',
  'c4-deployment.md',
  'c4-demo-hub.md',
];
const API_SCENARIOS_MD_PATH = path.join(SPECS_DIR, 'api-scenarios.md');
const DIAGRAMS_DIR = path.join(DOCS_DIR, 'diagrams');
const OUTPUT_HTML_PATH = path.join(DOCS_DIR, 'auth-platform-spec-guide.html');
const OUTPUT_MERGED_YAML_PATH = path.join(SPECS_DIR, 'auth-platform-all-v1.yaml');

const SERVICE_SPECS = [
  {
    key: 'member',
    label: 'Member API',
    file: 'identity-api-v1.yaml',
    prefix: 'Member_',
    tagPrefix: '[Member] ',
  },
  {
    key: 'auth',
    label: 'Auth Server',
    file: 'auth-server-v1.yaml',
    prefix: 'Auth_',
    tagPrefix: '[Auth Server] ',
  },
  {
    key: 'developer',
    label: 'Developer API',
    file: 'developer-api-v1.yaml',
    prefix: 'Developer_',
    tagPrefix: '[Developer] ',
  },
  {
    key: 'admin',
    label: 'Admin API',
    file: 'admin-api-v1.yaml',
    prefix: 'Admin_',
    tagPrefix: '[Admin] ',
  },
];

const COMPONENT_SECTIONS = [
  'schemas',
  'responses',
  'parameters',
  'examples',
  'requestBodies',
  'headers',
  'securitySchemes',
  'links',
  'callbacks',
];

const HTTP_METHODS = new Set(['get', 'put', 'post', 'delete', 'options', 'head', 'patch', 'trace']);

function deepClone(obj) {
  return JSON.parse(JSON.stringify(obj));
}

function escapeHtml(str) {
  return String(str)
    .replaceAll('&', '&amp;')
    .replaceAll('<', '&lt;')
    .replaceAll('>', '&gt;')
    .replaceAll('"', '&quot;')
    .replaceAll("'", '&#39;');
}

function safeJsonForHtmlScript(value) {
  return JSON.stringify(value)
    .replaceAll('<', '\\u003c')
    .replaceAll('>', '\\u003e')
    .replaceAll('&', '\\u0026')
    .replaceAll('\u2028', '\\u2028')
    .replaceAll('\u2029', '\\u2029');
}

function rewriteRefsAndSecurity(node, prefix) {
  if (Array.isArray(node)) {
    for (const item of node) {
      rewriteRefsAndSecurity(item, prefix);
    }
    return;
  }
  if (!node || typeof node !== 'object') {
    return;
  }

  for (const [k, v] of Object.entries(node)) {
    if (k === '$ref' && typeof v === 'string') {
      const m = v.match(/^#\/components\/([^/]+)\/(.+)$/);
      if (m && COMPONENT_SECTIONS.includes(m[1])) {
        node[k] = `#/components/${m[1]}/${prefix}${m[2]}`;
      }
    } else if (k === 'security' && Array.isArray(v)) {
      node[k] = v.map((reqObj) => {
        if (!reqObj || typeof reqObj !== 'object') return reqObj;
        const nextReq = {};
        for (const [schemeName, scopes] of Object.entries(reqObj)) {
          nextReq[`${prefix}${schemeName}`] = scopes;
        }
        return nextReq;
      });
    } else {
      rewriteRefsAndSecurity(v, prefix);
    }
  }
}

function mergeOpenApiSpecs(loadedServices, apiScenariosDescription) {
  const merged = {
    openapi: '3.0.3',
    info: {
      title: 'Auth Platform 全平台整合 API 規格 (All-in-One)',
      description: apiScenariosDescription.trim(),
      version: '1.0.0',
    },
    servers: loadedServices.flatMap((svc) =>
      (svc.spec.servers || []).map((s) => ({
        url: s.url,
        description: `[${svc.label}] ${s.description || s.url}`,
      }))
    ),
    tags: [
      {
        name: '[System] Health',
        description: '各微服務統一健康檢查端點（/health）',
      },
    ],
    paths: {},
    components: {},
  };

  for (const section of COMPONENT_SECTIONS) {
    merged.components[section] = {};
  }

  const seenOperationIds = new Set();
  const seenTags = new Set(['[System] Health']);
  const healthServers = [];

  for (const svc of loadedServices) {
    const spec = deepClone(svc.spec);
    rewriteRefsAndSecurity(spec, svc.prefix);

    for (const section of COMPONENT_SECTIONS) {
      const srcSection = spec.components?.[section];
      if (!srcSection) continue;
      for (const [name, def] of Object.entries(srcSection)) {
        merged.components[section][`${svc.prefix}${name}`] = def;
      }
    }

    for (const tag of spec.tags || []) {
      const prefixedTag = `${svc.tagPrefix}${tag.name}`;
      if (!seenTags.has(prefixedTag)) {
        seenTags.add(prefixedTag);
        merged.tags.push({
          name: prefixedTag,
          description: tag.description || '',
        });
      }
    }

    const rootSecurity = spec.security;
    const svcServers = spec.servers || [];

    for (const [rawPath, pathItem] of Object.entries(spec.paths || {})) {
      if (rawPath === '/health') {
        for (const s of svcServers) {
          healthServers.push(`- **${svc.label}**：\`${s.url}/health\`（${s.description || ''}）`);
        }
        continue;
      }

      if (merged.paths[rawPath]) {
        throw new Error(`OpenAPI 路徑衝突: ${rawPath} (${svc.file})`);
      }

      const nextPathItem = deepClone(pathItem);
      if (svcServers.length > 0 && !nextPathItem.servers) {
        nextPathItem.servers = svcServers;
      }

      for (const [method, op] of Object.entries(nextPathItem)) {
        if (!HTTP_METHODS.has(method.toLowerCase()) || !op || typeof op !== 'object') {
          continue;
        }

        const origTags = Array.isArray(op.tags) && op.tags.length > 0 ? op.tags : ['Default'];
        op.tags = origTags.map((t) => {
          const pt = `${svc.tagPrefix}${t}`;
          if (!seenTags.has(pt)) {
            seenTags.add(pt);
            merged.tags.push({ name: pt });
          }
          return pt;
        });

        if (op.operationId) {
          if (seenOperationIds.has(op.operationId)) {
            op.operationId = `${svc.prefix}${op.operationId}`;
          }
          seenOperationIds.add(op.operationId);
        }

        if (!op.security && rootSecurity) {
          op.security = deepClone(rootSecurity);
        }
      }

      merged.paths[rawPath] = nextPathItem;
    }
  }

  // 統一保留一份 /health 規格（對應各後端服務的 /health）
  merged.components.schemas.Shared_HealthResponse = {
    type: 'object',
    required: ['status'],
    properties: {
      status: { type: 'string', example: 'Healthy' },
    },
  };
  merged.paths['/health'] = {
    get: {
      tags: ['[System] Health'],
      summary: '微服務健康檢查 (/health)',
      description: [
        '3 個後端服務皆獨立提供 `GET /health` 端點供 Docker Compose / Load Balancer 探測：',
        ...healthServers,
      ].join('\n'),
      operationId: 'checkPlatformServiceHealth',
      security: [],
      responses: {
        '200': {
          description: '服務健康運作中',
          content: {
            'application/json': {
              schema: {
                $ref: '#/components/schemas/Shared_HealthResponse',
              },
            },
          },
        },
      },
    },
  };

  for (const section of COMPONENT_SECTIONS) {
    if (Object.keys(merged.components[section]).length === 0) {
      delete merged.components[section];
    }
  }

  // 過濾未被任何 Operation 使用到的空 Tag（例如各服務原本的 Health Tag 已統一併入 [System] Health）
  const usedTags = new Set();
  for (const pathItem of Object.values(merged.paths)) {
    for (const [method, op] of Object.entries(pathItem)) {
      if (HTTP_METHODS.has(method.toLowerCase()) && op && Array.isArray(op.tags)) {
        op.tags.forEach((t) => usedTags.add(t));
      }
    }
  }
  merged.tags = merged.tags.filter((t) => usedTags.has(t.name));

  return merged;
}

function extractLeadBlock(mdSource) {
  let remaining = mdSource;
  let docTitle = 'Auth Platform 統一身分與授權平台指南';
  let docSummaryMd = '';

  const h1Match = remaining.match(/^\s*#\s+([^\n]+)\n+/);
  if (h1Match) {
    docTitle = h1Match[1].trim();
    remaining = remaining.slice(h1Match[0].length);
  }

  const quoteMatch = remaining.match(/^\s*>\s*\*\*一句話定位\*\*[：:]\s*([^\n]+)\n+(?:---\n+)?/);
  if (quoteMatch) {
    docSummaryMd = quoteMatch[1].trim();
    remaining = remaining.slice(quoteMatch[0].length);
  } else {
    remaining = remaining.replace(/^\s*---\n+/, '');
  }

  return { docTitle, docSummaryMd, remainingMd: remaining };
}

function renderGuideMarkdown(mdSource, options = {}) {
  const { slugPrefix = '', idPrefix = 'guide', interactive = [] } = options;
  const toc = [];
  const usedSlugs = new Map();
  let diagramCount = 0;
  let embeddedDiagramCount = 0;
  let hasDynamicMermaid = false;

  const { docTitle, docSummaryMd, remainingMd } = extractLeadBlock(mdSource);

  // 抽出 <!-- diagram: id | caption --> 標記以配對接下來出現的 ```mermaid 區塊
  const diagramHints = [];
  const cleanedMd = remainingMd.replace(/<!--\s*diagram:\s*([a-zA-Z0-9_-]+)(?:\s*\|\s*([^>]+?))?\s*-->\s*\n(?=```mermaid)/g, (_, id, caption) => {
    diagramHints.push({ id: id.trim(), caption: (caption || '').trim() });
    return '';
  });

  function makeSlug(rawText) {
    const plain = rawText
      .replace(/<[^>]+>/g, '')
      .trim()
      .toLowerCase()
      .replace(/[^\p{L}\p{N}\s_-]+/gu, '')
      .replace(/\s+/g, '-')
      .replace(/-+/g, '-')
      .replace(/^-|-$/g, '') || 'section';

    const prefixed = slugPrefix ? `${slugPrefix}${plain}` : plain;
    const count = usedSlugs.get(prefixed) || 0;
    usedSlugs.set(prefixed, count + 1);
    return count === 0 ? prefixed : `${prefixed}-${count}`;
  }

  const renderer = new Renderer();
  const baseTable = Renderer.prototype.table;

  function unescapeHtmlEntities(str) {
    return String(str)
      .replaceAll('&amp;', '&')
      .replaceAll('&lt;', '<')
      .replaceAll('&gt;', '>')
      .replaceAll('&quot;', '"')
      .replaceAll('&#39;', "'");
  }

  renderer.heading = function ({ tokens, depth }) {
    const innerHtml = this.parser.parseInline(tokens);
    const plainText = unescapeHtmlEntities(innerHtml.replace(/<[^>]+>/g, '').trim());
    const slug = makeSlug(plainText);

    if (depth === 2 || depth === 3) {
      toc.push({ depth, id: slug, text: plainText });
    }
    return `<h${depth} id="${escapeHtml(slug)}"><a class="anchor-link" href="#${escapeHtml(slug)}" aria-label="章節連結">#</a>${innerHtml}</h${depth}>\n`;
  };

  renderer.code = function ({ text, lang }) {
    const normalizedLang = (lang || '').trim().toLowerCase();
    if (normalizedLang === 'mermaid') {
      const idx = ++diagramCount;
      const domKey = `${idPrefix}-${idx}`;
      const hint = diagramHints[idx - 1];
      const svgFile = hint ? path.join(DIAGRAMS_DIR, `${hint.id}.svg`) : null;
      const labelText = hint && hint.caption ? `圖 ${idx} · ${hint.caption}` : `流程圖 #${idx}`;
      // 有 archify 產出的互動 HTML 時，「互動檢視」開新分頁；否則使用內建縮放檢視器。
      const interactiveName = interactive[idx - 1];
      const hasInteractive = interactiveName && fs.existsSync(path.join(INTERACTIVE_DIR, `${interactiveName}.html`));
      const viewerButton = hasInteractive
        ? `<a class="btn-subtle btn-viewer" href="diagrams-interactive/${escapeHtml(interactiveName)}.html" target="_blank" rel="noopener">互動檢視（archify）</a>`
        : `<button type="button" class="btn-subtle btn-viewer" data-diagram-viewer>互動檢視</button>`;

      if (svgFile && fs.existsSync(svgFile)) {
        embeddedDiagramCount += 1;
        const svgContent = fs.readFileSync(svgFile, 'utf8').trim();
        return [
          `<figure class="diagram-figure" data-diagram-id="${escapeHtml(domKey)}" data-diagram-mode="inline-svg">`,
          `  <div class="diagram-toolbar">`,
          `    <span class="diagram-label">${escapeHtml(labelText)}</span>`,
          `    <div class="diagram-actions">`,
          `      ${viewerButton}`,
`      <button type="button" class="btn-subtle" data-diagram-zoom="${escapeHtml(domKey)}">放大檢視</button>`,
          `      <button type="button" class="btn-subtle" data-diagram-source="${escapeHtml(domKey)}">檢視 Mermaid</button>`,
          `    </div>`,
          `  </div>`,
          `  <div class="diagram-svg-host" id="diagram-svg-${escapeHtml(domKey)}">${svgContent}</div>`,
          `  <pre class="mermaid-src" id="mermaid-src-${escapeHtml(domKey)}" hidden>${escapeHtml(text)}</pre>`,
          `</figure>\n`,
        ].join('\n');
      }

      hasDynamicMermaid = true;
      return [
        `<figure class="diagram-figure" data-diagram-id="${escapeHtml(domKey)}" data-diagram-mode="mermaid-cdn">`,
        `  <div class="diagram-toolbar">`,
        `    <span class="diagram-label">${escapeHtml(labelText)}</span>`,
        `    <div class="diagram-actions">`,
        `      ${viewerButton}`,
`      <button type="button" class="btn-subtle" data-diagram-zoom="${escapeHtml(domKey)}">放大檢視</button>`,
        `      <button type="button" class="btn-subtle" data-diagram-source="${escapeHtml(domKey)}">檢視原始碼</button>`,
        `    </div>`,
        `  </div>`,
        `  <div class="mermaid-host" id="mermaid-host-${escapeHtml(domKey)}">載入流程圖中…</div>`,
        `  <pre class="mermaid-src" id="mermaid-src-${escapeHtml(domKey)}" hidden>${escapeHtml(text)}</pre>`,
        `</figure>\n`,
      ].join('\n');
    }

    const langLabel = normalizedLang ? escapeHtml(normalizedLang) : 'text';
    return [
      `<div class="code-block">`,
      `  <div class="code-toolbar">`,
      `    <span class="code-lang">${langLabel}</span>`,
      `    <button type="button" class="btn-subtle" data-copy-code>複製</button>`,
      `  </div>`,
      `  <pre><code class="language-${langLabel}">${escapeHtml(text)}</code></pre>`,
      `</div>\n`,
    ].join('\n');
  };

  renderer.table = function (token) {
    const html = baseTable.call(this, token);
    return `<div class="table-wrap">\n${html}</div>\n`;
  };

  const markedInstance = new Marked({
    gfm: true,
    breaks: false,
    renderer,
  });

  const bodyHtml = markedInstance.parse(cleanedMd);
  const docSummaryHtml = docSummaryMd ? markedInstance.parseInline(docSummaryMd) : '';
  return { bodyHtml, toc, diagramCount, embeddedDiagramCount, hasDynamicMermaid, docTitle, docSummaryHtml };
}

function buildTocHtml(toc) {
  return toc
    .map(
      (item) =>
        `<a class="toc-link toc-depth-${item.depth}" href="#${escapeHtml(item.id)}" data-toc-id="${escapeHtml(item.id)}">${escapeHtml(item.text)}</a>`
    )
    .join('\n');
}

function countSpecStats(mergedSpec) {
  let totalPaths = 0;
  let totalOps = 0;
  for (const pathItem of Object.values(mergedSpec.paths || {})) {
    totalPaths += 1;
    for (const [m, op] of Object.entries(pathItem || {})) {
      if (HTTP_METHODS.has(m.toLowerCase()) && op) {
        totalOps += 1;
      }
    }
  }
  return { totalPaths, totalOps };
}

function buildPaletteSelectHtml(defaultThemeId) {
  const categories = ['通用平衡', '技術文件與維運', '長文閱讀與護眼', '專刊編輯與報告', '極簡設計與協作'];
  const groups = categories
    .map((cat) => {
      const items = THEMES.filter((t) => t.category === cat);
      if (items.length === 0) return '';
      const opts = items
        .map((t) => {
          const sel = t.id === defaultThemeId ? ' selected' : '';
          return `<option value="${t.id}"${sel}>#${t.id} ${escapeHtml(t.name)}（${escapeHtml(t.lightName)}｜${escapeHtml(t.darkName)}）</option>`;
        })
        .join('');
      return `<optgroup label="${escapeHtml(cat)}">${opts}</optgroup>`;
    })
    .join('');
  return `<select id="palette-select" class="palette-select" aria-label="亮暗配色風格">${groups}</select>`;
}

function buildTldrHeroHtml({ docTitle, docSummaryHtml, diagramCount, embeddedDiagramCount, statesDiagramCount, totalPaths, totalOps }) {
  const diagramNote =
    embeddedDiagramCount === diagramCount
      ? '使用場景／離線正交 SVG'
      : '核心使用場景／互動流程圖';
  return `
    <header class="masthead" aria-label="文件主標題與關鍵摘要">
      <div class="masthead-top">
        <div class="masthead-copy">
          <div class="masthead-kicker">技術規格與架構導讀</div>
          <h1 class="masthead-title">${escapeHtml(docTitle)}</h1>
          <p class="masthead-summary">${docSummaryHtml}</p>
        </div>
        <div class="masthead-actions">
          <button type="button" class="btn-outline" id="tldr-go-states">檢視狀態機 (${statesDiagramCount})</button>
          <button type="button" class="btn-accent" id="tldr-go-api">瀏覽 API 規格</button>
        </div>
      </div>
      <div class="tldr-metrics">
        <div class="metric-cell metric-primary">
          <div class="metric-val">10</div>
          <div class="metric-label">Docker 編排容器（3 API / 3 Web / PG16 / OpenLDAP / Mailpit / SMSpit）</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">9 / ${diagramCount}</div>
          <div class="metric-label">${diagramNote}</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">${totalPaths} / ${totalOps}</div>
          <div class="metric-label">整合端點數 / API 操作數</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">${statesDiagramCount} × ${THEMES.length}</div>
          <div class="metric-label">核心領域狀態機 × 亮暗雙主題</div>
        </div>
      </div>
    </header>
  `;
}

function buildC4MastheadHtml({ docTitle, docSummaryHtml, diagramCount }) {
  return `
    <header class="masthead" aria-label="C4 架構模型標題與摘要">
      <div class="masthead-top">
        <div class="masthead-copy">
          <div class="masthead-kicker">系統脈絡、容器、元件、動態與部署</div>
          <div class="masthead-title" role="heading" aria-level="1">${escapeHtml(docTitle)}</div>
          <p class="masthead-summary">${docSummaryHtml}</p>
        </div>
        <div class="masthead-actions">
          <button type="button" class="btn-outline" id="c4-go-guide">回到導讀指南</button>
          <button type="button" class="btn-accent" id="c4-go-api">瀏覽 API 規格</button>
        </div>
      </div>
      <div class="tldr-metrics">
        <div class="metric-cell metric-primary">
          <div class="metric-val">${diagramCount}</div>
          <div class="metric-label">C4 Mermaid 圖（由 docs/architecture/*.md 渲染）</div>
        </div>
      </div>
    </header>`;
}

function buildStatesMastheadHtml({ docTitle, docSummaryHtml, diagramCount, embeddedDiagramCount }) {
  const diagramNote =
    embeddedDiagramCount === diagramCount
      ? '離線正交狀態機 SVG（支援亮暗與燈箱）'
      : '狀態機互動流程圖';
  return `
    <header class="masthead" aria-label="狀態機總覽標題與摘要">
      <div class="masthead-top">
        <div class="masthead-copy">
          <div class="masthead-kicker">領域生命週期與安全不變量</div>
          <div class="masthead-title" role="heading" aria-level="1">${escapeHtml(docTitle)}</div>
          <p class="masthead-summary">${docSummaryHtml}</p>
        </div>
        <div class="masthead-actions">
          <button type="button" class="btn-outline" id="states-go-guide">回到導讀指南</button>
          <button type="button" class="btn-accent" id="states-go-api">瀏覽 API 規格</button>
        </div>
      </div>
      <div class="tldr-metrics">
        <div class="metric-cell metric-primary">
          <div class="metric-val">${diagramCount}</div>
          <div class="metric-label">${diagramNote}</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">12</div>
          <div class="metric-label">涵蓋核心實體與憑證狀態模型</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">HEAD</div>
          <div class="metric-label">全數對齊現行程式碼（含 fcaf367 四狀態與缺口註記）</div>
        </div>
        <div class="metric-cell">
          <div class="metric-val">${THEMES.length}</div>
          <div class="metric-label">/to-html 亮暗雙主題即時連動</div>
        </div>
      </div>
    </header>
  `;
}

function parseCliArgs(argv) {
  const opts = {
    listThemes: false,
    themeInput: null,
    outPath: OUTPUT_HTML_PATH,
  };
  for (let i = 0; i < argv.length; i += 1) {
    const arg = argv[i];
    if (arg === '--list-themes') {
      opts.listThemes = true;
    } else if (arg === '--theme') {
      opts.themeInput = argv[i + 1];
      i += 1;
    } else if (arg.startsWith('--theme=')) {
      opts.themeInput = arg.slice('--theme='.length);
    } else if (arg === '--out') {
      opts.outPath = path.resolve(process.cwd(), argv[i + 1]);
      i += 1;
    } else if (arg.startsWith('--out=')) {
      opts.outPath = path.resolve(process.cwd(), arg.slice('--out='.length));
    }
  }
  return opts;
}

function clientRuntime() {
  var MERMAID_CDN = 'https://cdn.jsdelivr.net/npm/mermaid@11.4.1/dist/mermaid.min.js';
  var CDN_URLS = {
    scalarJs: 'https://cdn.jsdelivr.net/npm/@scalar/api-reference@1.88.0/dist/browser/standalone.min.js',
    redocJs: 'https://cdn.jsdelivr.net/npm/redoc@2.2.0/bundles/redoc.standalone.js',
    elementsJs: 'https://cdn.jsdelivr.net/npm/@stoplight/elements@8.4.2/web-components.min.js',
    elementsCss: 'https://cdn.jsdelivr.net/npm/@stoplight/elements@8.4.2/styles.min.css',
    rapidocJs: 'https://cdn.jsdelivr.net/npm/rapidoc@9.3.8/dist/rapidoc-min.js',
    swaggerJs: 'https://cdn.jsdelivr.net/npm/swagger-ui-dist@5.18.2/swagger-ui-bundle.js',
    swaggerCss: 'https://cdn.jsdelivr.net/npm/swagger-ui-dist@5.18.2/swagger-ui.css',
  };

  var OPENAPI_BUNDLE = JSON.parse(document.getElementById('openapi-bundle').textContent);
  var THEME_CATALOG = JSON.parse(document.getElementById('theme-catalog').textContent);

  function findThemeObj(id) {
    var num = Number(id);
    for (var i = 0; i < THEME_CATALOG.themes.length; i += 1) {
      if (THEME_CATALOG.themes[i].id === num) return THEME_CATALOG.themes[i];
    }
    return THEME_CATALOG.themes[0];
  }

  var initialPaletteId = THEME_CATALOG.defaultThemeId;
  try {
    var savedPalette = localStorage.getItem('auth-docs-palette');
    if (savedPalette) initialPaletteId = findThemeObj(savedPalette).id;
  } catch (e) {}

  var state = {
    tab: 'guide',
    specKey: 'all',
    engine: 'scalar',
    themePref: document.documentElement.dataset.themePref || 'system',
    paletteId: initialPaletteId,
  };

  var mermaidLoadPromise = null;
  var apiDirty = true;

  function safeJson(value) {
    return JSON.stringify(value)
      .replaceAll('<', '\\u003c')
      .replaceAll('>', '\\u003e')
      .replaceAll('&', '\\u0026')
      .replaceAll('\u2028', '\\u2028')
      .replaceAll('\u2029', '\\u2029');
  }

  function isDarkEffective() {
    if (state.themePref === 'dark') return true;
    if (state.themePref === 'light') return false;
    return window.matchMedia && window.matchMedia('(prefers-color-scheme: dark)').matches;
  }

  function getActivePalette(dark) {
    var themeObj = findThemeObj(state.paletteId);
    return dark ? themeObj.dark : themeObj.light;
  }

  function writeCssVariables(p, dark) {
    var rootStyle = document.documentElement.style;
    rootStyle.setProperty('--bg', p.bg);
    rootStyle.setProperty('--surface', p.surface);
    rootStyle.setProperty('--raised', p.raised);
    rootStyle.setProperty('--ink', p.ink);
    rootStyle.setProperty('--ink2', p.ink2);
    rootStyle.setProperty('--muted', p.muted);
    rootStyle.setProperty('--rule', p.rule);
    rootStyle.setProperty('--rule-strong', p.ruleStrong);
    rootStyle.setProperty('--accent', p.accent);
    rootStyle.setProperty('--accent-ink', p.accentInk);
    rootStyle.setProperty('--accent-soft', p.accentSoft);
    rootStyle.setProperty('--link', p.link);
    rootStyle.setProperty('--code-bg', p.codeBg);
    rootStyle.setProperty('--code-ink', p.codeInk);
    rootStyle.setProperty('--svg-paper', p.svgPaper);
    rootStyle.setProperty('--svg-node', p.svgNode);
    rootStyle.setProperty('--svg-stroke', p.svgStroke);
    rootStyle.setProperty('--svg-accent', p.svgAccent);
    rootStyle.setProperty('--svg-accent-fill', p.svgAccentFill);
    rootStyle.colorScheme = dark ? 'dark' : 'light';
  }

  function applyTheme(pref, paletteId) {
    if (pref !== undefined) {
      state.themePref = pref;
      try {
        localStorage.setItem('auth-docs-theme', pref);
      } catch (e) {}
    }
    if (paletteId !== undefined) {
      state.paletteId = findThemeObj(paletteId).id;
      try {
        localStorage.setItem('auth-docs-palette', String(state.paletteId));
      } catch (e) {}
    }

    var dark = isDarkEffective();
    var p = getActivePalette(dark);
    document.documentElement.dataset.themePref = state.themePref;
    document.documentElement.dataset.theme = dark ? 'dark' : 'light';
    writeCssVariables(p, dark);

    document.querySelectorAll('[data-theme-pref]').forEach(function (btn) {
      btn.classList.toggle('is-active', btn.dataset.themePref === state.themePref);
    });
    var palSelect = document.getElementById('palette-select');
    if (palSelect && Number(palSelect.value) !== state.paletteId) {
      palSelect.value = String(state.paletteId);
    }

    renderAllDiagrams();
    if (state.tab === 'api') {
      renderApiFrame();
    } else {
      apiDirty = true;
    }
  }

  function setTab(tab) {
    state.tab = tab === 'api' || tab === 'states' || tab === 'c4' ? tab : 'guide';
    document.querySelectorAll('.tab-btn').forEach(function (btn) {
      var active = btn.dataset.tab === state.tab;
      btn.classList.toggle('is-active', active);
      btn.setAttribute('aria-selected', active ? 'true' : 'false');
    });
    document.getElementById('view-guide').hidden = state.tab !== 'guide';
    document.getElementById('view-states').hidden = state.tab !== 'states';
    document.getElementById('view-c4').hidden = state.tab !== 'c4';
    document.getElementById('view-api').hidden = state.tab !== 'api';

    var mobileTocToggle = document.getElementById('mobile-toc-toggle');
    if (mobileTocToggle) {
      mobileTocToggle.hidden = state.tab === 'api';
    }

    if (state.tab === 'api' && apiDirty) {
      renderApiFrame();
    }
  }

  function loadMermaid() {
    if (window.mermaid) return Promise.resolve(window.mermaid);
    if (mermaidLoadPromise) return mermaidLoadPromise;

    mermaidLoadPromise = new Promise(function (resolve, reject) {
      var script = document.createElement('script');
      script.src = MERMAID_CDN;
      script.async = true;
      var timer = setTimeout(function () {
        reject(new Error('Mermaid 載入逾時'));
      }, 15000);
      script.onload = function () {
        clearTimeout(timer);
        if (window.mermaid) resolve(window.mermaid);
        else reject(new Error('Mermaid 物件未定義'));
      };
      script.onerror = function () {
        clearTimeout(timer);
        reject(new Error('無法連線至 Mermaid CDN'));
      };
      document.head.appendChild(script);
    });
    return mermaidLoadPromise;
  }

  var mermaidRenderQueue = Promise.resolve();

  function renderAllDiagrams() {
    var hosts = Array.prototype.slice.call(document.querySelectorAll('.mermaid-host'));
    if (hosts.length === 0) return;

    mermaidRenderQueue = mermaidRenderQueue.then(function () {
      return loadMermaid()
        .then(function (mermaid) {
          var dark = isDarkEffective();
          var p = getActivePalette(dark);
          mermaid.initialize({
            startOnLoad: false,
            securityLevel: 'loose',
            theme: 'base',
            flowchart: { curve: 'stepAfter' },
            fontFamily: "'Geist', 'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', sans-serif",
            themeVariables: {
              darkMode: dark,
              background: p.svgPaper,
              primaryColor: p.svgNode,
              primaryTextColor: p.ink,
              primaryBorderColor: p.svgStroke,
              lineColor: p.ink2,
              secondaryColor: p.raised,
              tertiaryColor: p.svgAccentFill,
              noteBkgColor: p.svgAccentFill,
              noteTextColor: p.ink,
              noteBorderColor: p.svgAccent,
              actorBkg: p.svgNode,
              actorBorder: p.svgAccent,
              actorTextColor: p.ink,
              actorLineColor: p.svgStroke,
              signalColor: p.ink,
              signalTextColor: p.ink,
              labelBoxBkgColor: p.svgPaper,
              labelBoxBorderColor: p.ruleStrong,
              labelTextColor: p.ink,
              loopTextColor: p.ink,
            },
          });

          var chain = Promise.resolve();
          hosts.forEach(function (host, index) {
            chain = chain.then(function () {
              var srcEl = host.parentElement.querySelector('.mermaid-src');
              var raw = srcEl ? srcEl.textContent : '';
              var renderId = 'mmd-' + (index + 1) + '-' + Date.now() + '-' + Math.floor(Math.random() * 10000);
              return mermaid
                .render(renderId, raw)
                .then(function (res) {
                  host.innerHTML = res.svg;
                })
                .catch(function (err) {
                  host.innerHTML = '<div class="diagram-error">流程圖渲染失敗：' + String(err && err.message ? err.message : err) + '</div>';
                  if (srcEl) srcEl.hidden = false;
                });
            });
          });
          return chain;
        })
        .catch(function (err) {
          hosts.forEach(function (host) {
            host.innerHTML =
              '<div class="diagram-error">目前無法載入流程圖繪製模組（可能為離線環境）：' +
              String(err.message || err) +
              '，已展開 Mermaid 原始碼供檢閱。</div>';
            var srcEl = host.parentElement.querySelector('.mermaid-src');
            if (srcEl) srcEl.hidden = false;
          });
        });
    });
  }

  function buildFallbackSummaryHtml(spec) {
    var paths = Object.entries(spec.paths || {})
      .map(function (entry) {
        var p = entry[0];
        var methods = Object.keys(entry[1])
          .filter(function (m) {
            return ['get', 'post', 'put', 'patch', 'delete'].indexOf(m.toLowerCase()) >= 0;
          })
          .map(function (m) {
            return m.toUpperCase();
          })
          .join(', ');
        return '<li><code>' + methods + '</code> <strong>' + p + '</strong></li>';
      })
      .join('');
    return (
      '<div class="offline-box">' +
      '<h2>無法載入 OpenAPI 檢視器（離線或 CDN 連線失敗）</h2>' +
      '<p>本檔為輕量整合入口，5 套 OpenAPI UI 透過版本鎖定 CDN 載入。若處於無網際網路環境，仍可於下方檢閱內嵌端點摘要，或點擊工具列「下載 JSON」離線匯入本地端工具。</p>' +
      '<h3>' +
      (spec.info && spec.info.title ? spec.info.title : 'OpenAPI') +
      '</h3>' +
      '<ul>' +
      paths +
      '</ul>' +
      '</div>'
    );
  }

  function buildApiSrcdoc(engine, spec, dark, palette) {
    var specJson = safeJson(spec);
    var closeTag = '<' + '/script>';

    var commonHead = [
      '<meta charset="UTF-8" />',
      '<meta name="viewport" content="width=device-width, initial-scale=1.0" />',
      '<style>',
      'html, body { margin: 0; padding: 0; background: ' +
        palette.bg +
        '; color: ' +
        palette.ink +
        '; font-family: -apple-system, BlinkMacSystemFont, "Segoe UI", "PingFang TC", "Noto Sans TC", sans-serif; }',
      '.loading-banner { padding: 28px; text-align: center; color: ' + palette.muted + '; font-size: 14px; }',
      '.offline-box { max-width: 820px; margin: 28px auto; padding: 22px 24px; background: ' +
        palette.surface +
        '; border: 1px solid ' +
        palette.rule +
        '; border-radius: 8px; line-height: 1.65; }',
      '.offline-box code { background: ' + palette.raised + '; padding: 2px 6px; border-radius: 4px; }',
      '</style>',
    ].join('\n');

    var offlineScript = [
      '<script>',
      'window.__specData = ' + specJson + ';',
      'window.__showOfflineFallback = function(reason) {',
      '  var root = document.getElementById("fallback-root") || document.body;',
      '  root.innerHTML = ' + safeJson(buildFallbackSummaryHtml(spec)) + ';',
      '  var p = document.createElement("p");',
      '  p.style.color = "' + palette.accent + '";',
      '  p.textContent = "詳細原因：" + reason;',
      '  var box = root.querySelector(".offline-box");',
      '  if (box) box.insertBefore(p, box.children[2] || null);',
      '};',
      'window.__cdnWatchdog = setTimeout(function() {',
      '  if (!window.__apiReady) window.__showOfflineFallback("CDN 載入超過 15 秒未回應");',
      '}, 15000);',
      closeTag,
    ].join('\n');

    if (engine === 'scalar') {
      return (
        '<!doctype html><html lang="zh-TW" data-theme="' +
        (dark ? 'dark' : 'light') +
        '"><head>' +
        commonHead +
        '<style>' +
        'body { --scalar-background-1: ' +
        palette.bg +
        '; --scalar-background-2: ' +
        palette.surface +
        '; --scalar-background-3: ' +
        palette.raised +
        '; --scalar-color-1: ' +
        palette.ink +
        '; --scalar-color-2: ' +
        palette.ink2 +
        '; --scalar-color-3: ' +
        palette.muted +
        '; --scalar-border-color: ' +
        palette.rule +
        '; --scalar-color-accent: ' +
        palette.accent +
        '; }' +
        '</style></head><body>' +
        '<div id="fallback-root"></div>' +
        '<div id="scalar-app"></div>' +
        offlineScript +
        '<script>' +
        'function initScalar() {' +
        '  try {' +
        '    if (window.Scalar && typeof window.Scalar.createApiReference === "function") {' +
        '      window.Scalar.createApiReference("#scalar-app", {' +
        '        content: window.__specData,' +
        '        darkMode: ' +
        (dark ? 'true' : 'false') +
        ',' +
        '        forceDarkModeState: "' +
        (dark ? 'dark' : 'light') +
        '",' +
        '        hideDarkModeToggle: true,' +
        '        withDefaultFonts: false' +
        '      });' +
        '      window.__apiReady = true; clearTimeout(window.__cdnWatchdog);' +
        '    } else { window.__showOfflineFallback("Scalar 初始化 API 不相容"); }' +
        '  } catch (e) { window.__showOfflineFallback(e.message || String(e)); }' +
        '}' +
        closeTag +
        '<script src="' +
        CDN_URLS.scalarJs +
        '" onload="initScalar()" onerror="window.__showOfflineFallback(\'Scalar CDN 載入失敗\')">' +
        closeTag +
        '</body></html>'
      );
    }

    if (engine === 'redoc') {
      var redocTheme = dark
        ? {
            colors: {
              primary: { main: palette.accent },
              text: { primary: palette.ink, secondary: palette.ink2 },
              http: { get: '#6fb38a', post: '#6ea3d8', put: '#d8a657', delete: '#e07a6d', patch: '#b48ead' },
            },
            sidebar: { backgroundColor: palette.surface, textColor: palette.ink2, activeTextColor: palette.accent },
            rightPanel: { backgroundColor: palette.bg, textColor: palette.ink },
            schema: { nestedBackground: palette.raised, typeNameColor: palette.accent, typeTitleColor: palette.ink },
            typography: {
              fontSize: '15px',
              fontFamily: "'Geist', 'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', sans-serif",
              headings: { fontFamily: "'Geist', 'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', sans-serif" },
              code: { backgroundColor: palette.raised, color: palette.ink },
            },
          }
        : {
            colors: { primary: { main: palette.accent }, text: { primary: palette.ink, secondary: palette.ink2 } },
            sidebar: { backgroundColor: palette.raised, textColor: palette.ink, activeTextColor: palette.accent },
            rightPanel: { backgroundColor: '#242320', textColor: '#f5f3ec' },
            typography: { fontSize: '15px' },
          };

      var redocDarkCss = dark
        ? [
            'body, .redoc-wrap { background: ' + palette.bg + ' !important; color: ' + palette.ink + ' !important; }',
            '.menu-content { background: ' + palette.surface + ' !important; border-right: 1px solid ' + palette.rule + ' !important; }',
            '.api-content { background: ' + palette.bg + ' !important; }',
            '.api-content h1, .api-content h2, .api-content h3, .api-content h4, .api-content p, .api-content li, .api-content td, .api-content th { color: ' + palette.ink + ' !important; }',
            '.api-content table, .api-content tr, .api-content td, .api-content th { border-color: ' + palette.rule + ' !important; background: transparent !important; }',
            'button { color: ' + palette.ink + ' !important; }',
            '[data-role="response-button"], .sc-jrcTuL { background: ' + palette.raised + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
            '.search-input, input { background: ' + palette.raised + ' !important; color: ' + palette.ink + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
          ].join('\n')
        : '.redoc-wrap { background: ' + palette.bg + ' !important; } .menu-content { background: ' + palette.raised + ' !important; border-right: 1px solid ' + palette.rule + ' !important; }';

      return (
        '<!doctype html><html lang="zh-TW"><head>' +
        commonHead +
        '<style>' +
        redocDarkCss +
        '</style></head><body>' +
        '<div id="fallback-root"></div>' +
        '<div id="redoc-container"><div class="loading-banner">載入 Redoc 檢視器中…</div></div>' +
        offlineScript +
        '<script>' +
        'function initRedoc() {' +
        '  try {' +
        '    window.Redoc.init(window.__specData, { scrollYOffset: 0, hideDownloadButton: false, theme: ' +
        safeJson(redocTheme) +
        ' }, document.getElementById("redoc-container"), function(err) {' +
        '      if (err) window.__showOfflineFallback(err.message || String(err));' +
        '      else { window.__apiReady = true; clearTimeout(window.__cdnWatchdog); }' +
        '    });' +
        '  } catch (e) { window.__showOfflineFallback(e.message || String(e)); }' +
        '}' +
        closeTag +
        '<script src="' +
        CDN_URLS.redocJs +
        '" onload="initRedoc()" onerror="window.__showOfflineFallback(\'Redoc CDN 載入失敗\')">' +
        closeTag +
        '</body></html>'
      );
    }

    if (engine === 'elements') {
      var elementsDarkCss = dark
        ? [
            'html, body { background: ' + palette.bg + ' !important; color: ' + palette.ink + ' !important; }',
            '.sl-elements, .sl-elements-api, [data-theme] {',
            '  --color-canvas-pure: ' + palette.bg + ';',
            '  --color-canvas-50: ' + palette.surface + ';',
            '  --color-canvas-100: ' + palette.surface + ';',
            '  --color-canvas-200: ' + palette.raised + ';',
            '  --color-canvas-300: ' + palette.rule + ';',
            '  --color-canvas-dialog: ' + palette.surface + ';',
            '  --color-canvas-tint: ' + palette.raised + ';',
            '  --color-text: ' + palette.ink + ';',
            '  --color-text-heading: ' + palette.ink + ';',
            '  --color-text-muted: ' + palette.muted + ';',
            '  --color-text-light: ' + palette.muted + ';',
            '  --color-border: ' + palette.rule + ';',
            '  --color-border-dark: ' + palette.ruleStrong + ';',
            '  --color-border-light: ' + palette.raised + ';',
            '  --color-primary: ' + palette.accent + ';',
            '  color: ' + palette.ink + ' !important;',
            '  background-color: ' + palette.bg + ' !important;',
            '}',
            '.sl-elements .sl-bg-canvas, .sl-elements .sl-bg-canvas-100, .sl-elements .sl-bg-canvas-200, .sl-elements .sl-bg-canvas-pure { background-color: ' + palette.surface + ' !important; }',
            '.sl-elements .sl-bg-canvas-50 { background-color: ' + palette.bg + ' !important; }',
            '.sl-elements .sl-text-heading, .sl-elements h1, .sl-elements h2, .sl-elements h3, .sl-elements h4 { color: ' + palette.ink + ' !important; }',
            '.sl-elements .sl-text-body, .sl-elements p, .sl-elements td, .sl-elements th, .sl-elements label, .sl-elements span { color: ' + palette.ink2 + '; }',
            '.sl-elements input, .sl-elements select, .sl-elements textarea { background: ' + palette.raised + ' !important; color: ' + palette.ink + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
          ].join('\n')
        : [
            'html, body { background: ' + palette.bg + ' !important; color: ' + palette.ink + ' !important; }',
            '.sl-elements { --color-canvas-pure: ' + palette.surface + '; --color-canvas-100: ' + palette.bg + '; --color-canvas-50: ' + palette.raised + '; --color-primary: ' + palette.accent + '; --color-text: ' + palette.ink + '; --color-border: ' + palette.rule + '; }',
            '.sl-elements .sl-bg-canvas-pure { background-color: ' + palette.bg + ' !important; }',
          ].join('\n');

      return (
        '<!doctype html><html lang="zh-TW"><head>' +
        commonHead +
        '<link rel="stylesheet" href="' +
        CDN_URLS.elementsCss +
        '" />' +
        '<style>body { height: 100vh; } elements-api { display: block; height: 100%; } ' +
        elementsDarkCss +
        '</style>' +
        '</head><body>' +
        '<div id="fallback-root"></div>' +
        '<elements-api id="elements-app" router="hash" layout="sidebar"></elements-api>' +
        offlineScript +
        '<script>' +
        'function initElements() {' +
        '  try {' +
        '    var el = document.getElementById("elements-app");' +
        '    el.apiDescriptionDocument = JSON.stringify(window.__specData);' +
        '    window.__apiReady = true; clearTimeout(window.__cdnWatchdog);' +
        '  } catch (e) { window.__showOfflineFallback(e.message || String(e)); }' +
        '}' +
        closeTag +
        '<script src="' +
        CDN_URLS.elementsJs +
        '" onload="initElements()" onerror="window.__showOfflineFallback(\'Stoplight Elements CDN 載入失敗\')">' +
        closeTag +
        '</body></html>'
      );
    }

    if (engine === 'rapidoc') {
      var rapiAttrs =
        'theme="' +
        (dark ? 'dark' : 'light') +
        '" bg-color="' +
        palette.bg +
        '" text-color="' +
        palette.ink +
        '" header-color="' +
        palette.surface +
        '" nav-bg-color="' +
        palette.raised +
        '" nav-text-color="' +
        palette.ink +
        '" nav-hover-bg-color="' +
        palette.surface +
        '" nav-accent-color="' +
        palette.accent +
        '" primary-color="' +
        palette.accent +
        '"';

      return (
        '<!doctype html><html lang="zh-TW"><head>' +
        commonHead +
        '<style>rapi-doc { width: 100%; height: 100vh; display: block; }</style>' +
        '</head><body>' +
        '<div id="fallback-root"></div>' +
        '<rapi-doc id="rapidoc-app" render-style="read" show-header="false" allow-try="true" schema-style="tree" ' +
        rapiAttrs +
        '></rapi-doc>' +
        offlineScript +
        '<script>' +
        'function initRapidoc() {' +
        '  customElements.whenDefined("rapi-doc").then(function() {' +
        '    var el = document.getElementById("rapidoc-app");' +
        '    el.loadSpec(window.__specData);' +
        '    window.__apiReady = true; clearTimeout(window.__cdnWatchdog);' +
        '  }).catch(function(e) { window.__showOfflineFallback(e.message || String(e)); });' +
        '}' +
        closeTag +
        '<script src="' +
        CDN_URLS.rapidocJs +
        '" onload="initRapidoc()" onerror="window.__showOfflineFallback(\'RapiDoc CDN 載入失敗\')">' +
        closeTag +
        '</body></html>'
      );
    }

    var swaggerThemeCss = dark
      ? [
          'body, .swagger-ui { background: ' + palette.bg + ' !important; color: ' + palette.ink + ' !important; }',
          '.swagger-ui .info .title, .swagger-ui .info h1, .swagger-ui .info h2, .swagger-ui .info h3, .swagger-ui .info p, .swagger-ui .info li, .swagger-ui .opblock-tag, .swagger-ui .opblock .opblock-summary-path, .swagger-ui .opblock .opblock-summary-description, .swagger-ui .opblock-description-wrapper p, .swagger-ui .parameter__name, .swagger-ui .parameter__type, .swagger-ui table thead tr th, .swagger-ui table tbody tr td, .swagger-ui .response-col_status, .swagger-ui .response-col_description, .swagger-ui .model-title, .swagger-ui .model, .swagger-ui label, .swagger-ui .tab li button.tablinks { color: ' + palette.ink + ' !important; }',
          '.swagger-ui .scheme-container { background: ' + palette.surface + ' !important; box-shadow: none !important; border-top: 1px solid ' + palette.rule + '; border-bottom: 1px solid ' + palette.rule + '; }',
          '.swagger-ui .opblock-tag { border-bottom-color: ' + palette.rule + ' !important; }',
          '.swagger-ui .opblock { background: ' + palette.surface + ' !important; border-color: ' + palette.rule + ' !important; box-shadow: none !important; }',
          '.swagger-ui .opblock .opblock-section-header { background: ' + palette.raised + ' !important; box-shadow: none !important; }',
          '.swagger-ui .opblock .opblock-section-header h4 { color: ' + palette.ink + ' !important; }',
          '.swagger-ui section.models { background: ' + palette.surface + ' !important; border-color: ' + palette.rule + ' !important; }',
          '.swagger-ui section.models h4 { color: ' + palette.ink + ' !important; border-bottom-color: ' + palette.rule + ' !important; }',
          '.swagger-ui section.models .model-container { background: ' + palette.raised + ' !important; }',
          '.swagger-ui select, .swagger-ui input[type=text], .swagger-ui input[type=password], .swagger-ui textarea { background: ' + palette.raised + ' !important; color: ' + palette.ink + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
          '.swagger-ui .btn { background: ' + palette.raised + ' !important; color: ' + palette.ink + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
          '.swagger-ui .btn.authorize { color: ' + palette.accent + ' !important; border-color: ' + palette.accent + ' !important; }',
          '.swagger-ui .dialog-ux .modal-ux { background: ' + palette.surface + ' !important; border-color: ' + palette.ruleStrong + ' !important; }',
          '.swagger-ui .dialog-ux .modal-ux-header h3 { color: ' + palette.ink + ' !important; }',
          '.swagger-ui svg { fill: currentColor; }',
        ].join('\n')
      : [
          'body, .swagger-ui { background: ' + palette.bg + ' !important; color: ' + palette.ink + ' !important; }',
          '.swagger-ui .scheme-container { background: ' + palette.surface + ' !important; box-shadow: none !important; border-top: 1px solid ' + palette.rule + '; border-bottom: 1px solid ' + palette.rule + '; }',
        ].join('\n');

    return (
      '<!doctype html><html lang="zh-TW"><head>' +
      commonHead +
      '<link rel="stylesheet" href="' +
      CDN_URLS.swaggerCss +
      '" />' +
      '<style>.swagger-ui .topbar { display: none; } ' +
      swaggerThemeCss +
      '</style>' +
      '</head><body>' +
      '<div id="fallback-root"></div>' +
      '<div id="swagger-ui"><div class="loading-banner">載入 Swagger UI 中…</div></div>' +
      offlineScript +
      '<script>' +
      'function initSwagger() {' +
      '  try {' +
      '    window.SwaggerUIBundle({' +
      '      spec: window.__specData,' +
      '      dom_id: "#swagger-ui",' +
      '      deepLinking: false,' +
      '      presets: [window.SwaggerUIBundle.presets.apis],' +
      '      layout: "BaseLayout"' +
      '    });' +
      '    window.__apiReady = true; clearTimeout(window.__cdnWatchdog);' +
      '  } catch (e) { window.__showOfflineFallback(e.message || String(e)); }' +
      '}' +
      closeTag +
      '<script src="' +
      CDN_URLS.swaggerJs +
      '" onload="initSwagger()" onerror="window.__showOfflineFallback(\'Swagger UI CDN 載入失敗\')">' +
      closeTag +
      '</body></html>'
    );
  }

  function renderApiFrame() {
    var spec = OPENAPI_BUNDLE[state.specKey] || OPENAPI_BUNDLE.all;
    var dark = isDarkEffective();
    var palette = getActivePalette(dark);
    var frame = document.getElementById('api-frame');
    frame.srcdoc = buildApiSrcdoc(state.engine, spec, dark, palette);
    apiDirty = false;
  }

  function navigateTab(tab, hashValue) {
    setTab(tab);
    var targetHash = hashValue || '#' + state.tab;
    try {
      if (location.hash !== targetHash) {
        history.replaceState(null, '', targetHash);
      }
    } catch (e) {}
  }

  document.querySelectorAll('.tab-btn').forEach(function (btn) {
    btn.addEventListener('click', function () {
      navigateTab(btn.dataset.tab);
    });
  });

  var tldrGoApi = document.getElementById('tldr-go-api');
  if (tldrGoApi) {
    tldrGoApi.addEventListener('click', function () {
      navigateTab('api', '#api');
    });
  }
  var tldrGoStates = document.getElementById('tldr-go-states');
  if (tldrGoStates) {
    tldrGoStates.addEventListener('click', function () {
      navigateTab('states', '#states');
    });
  }
  var statesGoGuide = document.getElementById('states-go-guide');
  if (statesGoGuide) {
    statesGoGuide.addEventListener('click', function () {
      navigateTab('guide', '#guide');
    });
  }
  ['c4-go-guide', 'c4-go-api'].forEach(function (id) {
    var el = document.getElementById(id);
    if (el) {
      el.addEventListener('click', function () {
        navigateTab(id === 'c4-go-api' ? 'api' : 'guide', id === 'c4-go-api' ? '#api' : '#guide');
      });
    }
  });
  var statesGoApi = document.getElementById('states-go-api');
  if (statesGoApi) {
    statesGoApi.addEventListener('click', function () {
      navigateTab('api', '#api');
    });
  }

  document.querySelectorAll('[data-theme-pref]').forEach(function (btn) {
    btn.addEventListener('click', function () {
      applyTheme(btn.dataset.themePref, undefined);
    });
  });

  var paletteSelect = document.getElementById('palette-select');
  if (paletteSelect) {
    paletteSelect.addEventListener('change', function () {
      applyTheme(undefined, paletteSelect.value);
    });
  }

  if (window.matchMedia) {
    window.matchMedia('(prefers-color-scheme: dark)').addEventListener('change', function () {
      if (state.themePref === 'system') applyTheme('system', undefined);
    });
  }

  document.querySelectorAll('#spec-selector [data-spec]').forEach(function (btn) {
    btn.addEventListener('click', function () {
      state.specKey = btn.dataset.spec;
      document.querySelectorAll('#spec-selector [data-spec]').forEach(function (b) {
        b.classList.toggle('is-active', b.dataset.spec === state.specKey);
      });
      renderApiFrame();
    });
  });

  document.querySelectorAll('#engine-selector [data-engine]').forEach(function (btn) {
    btn.addEventListener('click', function () {
      state.engine = btn.dataset.engine;
      document.querySelectorAll('#engine-selector [data-engine]').forEach(function (b) {
        b.classList.toggle('is-active', b.dataset.engine === state.engine);
      });
      renderApiFrame();
    });
  });

  document.getElementById('download-openapi-json').addEventListener('click', function () {
    var spec = OPENAPI_BUNDLE[state.specKey] || OPENAPI_BUNDLE.all;
    var blob = new Blob([JSON.stringify(spec, null, 2)], { type: 'application/json' });
    var url = URL.createObjectURL(blob);
    var a = document.createElement('a');
    a.href = url;
    a.download = 'auth-platform-' + state.specKey + '-v1.json';
    document.body.appendChild(a);
    a.click();
    a.remove();
    setTimeout(function () {
      URL.revokeObjectURL(url);
    }, 1000);
  });

  function bindDocPanel(sidebarId, filterId, navId, contentId) {
    var sidebar = document.getElementById(sidebarId);
    var filter = document.getElementById(filterId);
    var nav = document.getElementById(navId);
    var content = document.getElementById(contentId);
    if (!sidebar || !filter || !nav || !content) return;

    filter.addEventListener('input', function () {
      var q = filter.value.trim().toLowerCase();
      nav.querySelectorAll('.toc-link').forEach(function (link) {
        var match = !q || link.textContent.toLowerCase().indexOf(q) >= 0;
        link.hidden = !match;
      });
    });

    nav.querySelectorAll('.toc-link').forEach(function (link) {
      link.addEventListener('click', function () {
        sidebar.classList.remove('is-open');
      });
    });

    var headings = Array.prototype.slice.call(content.querySelectorAll('h2[id], h3[id]'));
    if ('IntersectionObserver' in window && headings.length > 0) {
      var observer = new IntersectionObserver(
        function (entries) {
          entries.forEach(function (entry) {
            if (entry.isIntersecting) {
              var id = entry.target.id;
              nav.querySelectorAll('.toc-link').forEach(function (l) {
                l.classList.toggle('is-active', l.dataset.tocId === id);
              });
            }
          });
        },
        { rootMargin: '-70px 0px -75% 0px', threshold: 0.01 }
      );
      headings.forEach(function (h) {
        observer.observe(h);
      });
    }
  }

  bindDocPanel('toc-sidebar', 'toc-filter', 'toc-nav', 'guide-content');
  bindDocPanel('states-toc-sidebar', 'states-toc-filter', 'states-toc-nav', 'states-content');
  bindDocPanel('c4-toc-sidebar', 'c4-toc-filter', 'c4-toc-nav', 'c4-content');

  document.getElementById('mobile-toc-toggle').addEventListener('click', function () {
    var activeSidebarId = state.tab === 'states' ? 'states-toc-sidebar' : state.tab === 'c4' ? 'c4-toc-sidebar' : 'toc-sidebar';
    var activeSidebar = document.getElementById(activeSidebarId);
    if (activeSidebar) activeSidebar.classList.toggle('is-open');
  });

  var modal = document.getElementById('diagram-modal');
  var modalBody = document.getElementById('modal-body');
  var modalTitle = document.getElementById('modal-title');

  document.querySelector('main').addEventListener('click', function (ev) {
    var viewerBtn = ev.target.closest('[data-diagram-viewer]');
    if (viewerBtn) {
      var vfig = viewerBtn.closest('.diagram-figure');
      var vsvg = vfig ? vfig.querySelector('.diagram-svg-host svg, .mermaid-host svg') : null;
      if (vsvg) openViewer(vfig.querySelector('.diagram-label').textContent, vsvg);
      return;
    }

    var zoomBtn = ev.target.closest('[data-diagram-zoom]');
    if (zoomBtn) {
      var fig = zoomBtn.closest('.diagram-figure');
      var svg = fig ? fig.querySelector('.diagram-svg-host svg, .mermaid-host svg') : null;
      if (svg) {
        modalTitle.textContent = fig.querySelector('.diagram-label').textContent + ' — 放大檢視';
        modalBody.innerHTML = '';
        modalBody.appendChild(svg.cloneNode(true));
        modal.hidden = false;
      }
      return;
    }

    var srcBtn = ev.target.closest('[data-diagram-source]');
    if (srcBtn) {
      var fig2 = srcBtn.closest('.diagram-figure');
      var pre = fig2 ? fig2.querySelector('.mermaid-src') : null;
      if (pre) {
        pre.hidden = !pre.hidden;
        var mode = fig2.getAttribute('data-diagram-mode');
        srcBtn.textContent = pre.hidden ? (mode === 'inline-svg' ? '檢視 Mermaid' : '檢視原始碼') : '隱藏原始碼';
      }
      return;
    }

    var copyBtn = ev.target.closest('[data-copy-code]');
    if (copyBtn) {
      var block = copyBtn.closest('.code-block');
      var code = block ? block.querySelector('pre code') : null;
      if (code && navigator.clipboard) {
        navigator.clipboard.writeText(code.textContent).then(function () {
          copyBtn.textContent = '已複製';
          setTimeout(function () {
            copyBtn.textContent = '複製';
          }, 1500);
        });
      }
    }
  });

  var viewer = document.getElementById('viewer-modal');
  var vStage = document.getElementById('viewer-stage');
  var vSearch = document.getElementById('viewer-search');
  var vLabel = document.getElementById('viewer-zoom-label');
  var vSvg = null;
  var vs = { k: 1, x: 0, y: 0, w: 0, h: 0 };

  function vApply() {
    if (!vSvg) return;
    vSvg.style.transform = 'translate(' + vs.x + 'px,' + vs.y + 'px) scale(' + vs.k + ')';
    vLabel.textContent = Math.round(vs.k * 100) + '%';
  }
  function vFit() {
    var r = vStage.getBoundingClientRect();
    vs.k = Math.min(r.width / vs.w, r.height / vs.h, 3);
    vs.x = (r.width - vs.w * vs.k) / 2;
    vs.y = (r.height - vs.h * vs.k) / 2;
    vApply();
  }
  function vZoomAt(factor, cx, cy) {
    var nk = Math.max(0.1, Math.min(8, vs.k * factor));
    vs.x = cx - (cx - vs.x) * (nk / vs.k);
    vs.y = cy - (cy - vs.y) * (nk / vs.k);
    vs.k = nk;
    vApply();
  }
  function vCenterOn(el) {
    var b = el.getBoundingClientRect();
    var r = vStage.getBoundingClientRect();
    vs.x += r.left + r.width / 2 - (b.left + b.width / 2);
    vs.y += r.top + r.height / 2 - (b.top + b.height / 2);
    vApply();
  }
  function vSearchRun() {
    if (!vSvg) return;
    var q = vSearch.value.trim().toLowerCase();
    var texts = Array.prototype.slice.call(vSvg.querySelectorAll('text, .nodeLabel, .edgeLabel, tspan'));
    texts.forEach(function (t) { t.classList.remove('viewer-hit', 'viewer-dim'); });
    if (!q) return;
    var first = null;
    texts.forEach(function (t) {
      if (t.tagName.toLowerCase() === 'tspan' && t.closest('text')) return;
      if ((t.textContent || '').toLowerCase().indexOf(q) >= 0) {
        t.classList.add('viewer-hit');
        if (!first) first = t;
      } else {
        t.classList.add('viewer-dim');
      }
    });
    if (first) vCenterOn(first);
  }
  function openViewer(title, svg) {
    document.getElementById('viewer-title').textContent = title + ' — 互動檢視';
    vStage.innerHTML = '';
    vSvg = svg.cloneNode(true);
    var vb = vSvg.viewBox && vSvg.viewBox.baseVal;
    vs.w = vb && vb.width ? vb.width : svg.getBoundingClientRect().width || 800;
    vs.h = vb && vb.height ? vb.height : svg.getBoundingClientRect().height || 600;
    vSvg.removeAttribute('style');
    vSvg.setAttribute('width', vs.w);
    vSvg.setAttribute('height', vs.h);
    vStage.appendChild(vSvg);
    vSearch.value = '';
    viewer.hidden = false;
    vFit();
  }
  function closeViewer() { viewer.hidden = true; vStage.innerHTML = ''; vSvg = null; }

  vStage.addEventListener('wheel', function (ev) {
    ev.preventDefault();
    var r = vStage.getBoundingClientRect();
    vZoomAt(ev.deltaY < 0 ? 1.12 : 1 / 1.12, ev.clientX - r.left, ev.clientY - r.top);
  }, { passive: false });
  var vDrag = null;
  vStage.addEventListener('pointerdown', function (ev) {
    vDrag = { x: ev.clientX - vs.x, y: ev.clientY - vs.y };
    vStage.classList.add('is-dragging');
    vStage.setPointerCapture(ev.pointerId);
  });
  vStage.addEventListener('pointermove', function (ev) {
    if (!vDrag) return;
    vs.x = ev.clientX - vDrag.x;
    vs.y = ev.clientY - vDrag.y;
    vApply();
  });
  ['pointerup', 'pointercancel'].forEach(function (n) {
    vStage.addEventListener(n, function () { vDrag = null; vStage.classList.remove('is-dragging'); });
  });
  vStage.addEventListener('dblclick', vFit);
  vSearch.addEventListener('input', vSearchRun);
  document.getElementById('viewer-fit').addEventListener('click', vFit);
  document.getElementById('viewer-zoom-in').addEventListener('click', function () {
    var r = vStage.getBoundingClientRect(); vZoomAt(1.25, r.width / 2, r.height / 2);
  });
  document.getElementById('viewer-zoom-out').addEventListener('click', function () {
    var r = vStage.getBoundingClientRect(); vZoomAt(0.8, r.width / 2, r.height / 2);
  });
  document.getElementById('viewer-close').addEventListener('click', closeViewer);
  viewer.addEventListener('click', function (ev) { if (ev.target === viewer) closeViewer(); });
  document.addEventListener('keydown', function (ev) {
    if (ev.key === 'Escape' && !viewer.hidden) closeViewer();
  });

  document.getElementById('modal-close').addEventListener('click', function () {
    modal.hidden = true;
  });
  modal.addEventListener('click', function (ev) {
    if (ev.target === modal) modal.hidden = true;
  });
  document.addEventListener('keydown', function (ev) {
    if (ev.key === 'Escape' && !modal.hidden) modal.hidden = true;
  });

  function syncTabFromHash() {
    var rawHash = (location.hash || '').slice(1);
    if (rawHash === 'api') {
      setTab('api');
      return;
    }
    if (rawHash === 'c4' || rawHash.indexOf('c4-') === 0) {
      setTab('c4');
      if (rawHash.indexOf('c4-') === 0) {
        requestAnimationFrame(function () {
          var c4El = document.getElementById(decodeURIComponent(rawHash));
          if (c4El) c4El.scrollIntoView();
        });
      }
      return;
    }
    if (rawHash === 'states' || rawHash.indexOf('sm-') === 0) {
      setTab('states');
      if (rawHash.indexOf('sm-') === 0) {
        requestAnimationFrame(function () {
          var targetEl = document.getElementById(decodeURIComponent(rawHash));
          if (targetEl) targetEl.scrollIntoView();
        });
      }
      return;
    }
    setTab('guide');
    if (rawHash && rawHash !== 'guide') {
      requestAnimationFrame(function () {
        try {
          var targetEl2 = document.getElementById(decodeURIComponent(rawHash));
          if (targetEl2) targetEl2.scrollIntoView();
        } catch (e) {}
      });
    }
  }

  window.addEventListener('hashchange', syncTabFromHash);
  applyTheme(state.themePref);
  syncTabFromHash();
}

function buildHtmlDocument({
  guideHtml,
  toc,
  diagramCount,
  embeddedDiagramCount,
  docTitle,
  docSummaryHtml,
  statesHtml,
  statesToc,
  statesDiagramCount,
  statesEmbeddedDiagramCount,
  statesTitle,
  statesSummaryHtml,
  c4Html,
  c4Toc,
  c4DiagramCount,
  c4Title,
  c4SummaryHtml,
  specsMap,
  totalPaths,
  totalOps,
  defaultTheme,
}) {
  const tocHtml = buildTocHtml(toc);
  const statesTocHtml = buildTocHtml(statesToc);
  const c4TocHtml = buildTocHtml(c4Toc);
  const c4MastheadHtml = buildC4MastheadHtml({ docTitle: c4Title, docSummaryHtml: c4SummaryHtml, diagramCount: c4DiagramCount });
  const bundleJson = safeJsonForHtmlScript(specsMap);
  const themeCatalogJson = safeJsonForHtmlScript({
    defaultThemeId: defaultTheme.id,
    themes: THEMES,
  });
  const paletteSelectHtml = buildPaletteSelectHtml(defaultTheme.id);
  const tldrHeroHtml = buildTldrHeroHtml({
    docTitle,
    docSummaryHtml,
    diagramCount,
    embeddedDiagramCount,
    statesDiagramCount,
    totalPaths,
    totalOps,
  });
  const statesMastheadHtml = buildStatesMastheadHtml({
    docTitle: statesTitle,
    docSummaryHtml: statesSummaryHtml,
    diagramCount: statesDiagramCount,
    embeddedDiagramCount: statesEmbeddedDiagramCount,
  });
  const dl = defaultTheme.light;
  const dd = defaultTheme.dark;

  return `<!doctype html>
<html lang="zh-Hant" data-theme="light">
<head>
  <meta charset="UTF-8" />
  <meta name="viewport" content="width=device-width, initial-scale=1.0" />
  <title>${escapeHtml(docTitle)} — 導讀指南與 OpenAPI 規格中心</title>
  <link rel="preconnect" href="https://fonts.googleapis.com" />
  <link rel="preconnect" href="https://fonts.gstatic.com" crossorigin />
  <link href="https://fonts.googleapis.com/css2?family=Geist+Mono:wght@400;500;600&family=Geist:wght@400;500;600&family=Noto+Sans+TC:wght@400;500;600;700&family=Noto+Serif+TC:wght@600;700&display=swap" rel="stylesheet" />
  <script>
    (function () {
      try {
        var pref = localStorage.getItem('auth-docs-theme') || 'system';
        var dark = pref === 'dark' || (pref === 'system' && window.matchMedia('(prefers-color-scheme: dark)').matches);
        document.documentElement.dataset.themePref = pref;
        document.documentElement.dataset.theme = dark ? 'dark' : 'light';
      } catch (e) {}
    })();
  </script>
  <style>
    /* 預設主題：${escapeHtml(defaultTheme.name)}（亮色：${escapeHtml(defaultTheme.lightName)} / 深色：${escapeHtml(defaultTheme.darkName)}），無陰影與 AI 裝飾元素 */
    :root,
    html[data-theme="light"] {
      color-scheme: light;
      --bg: ${dl.bg};
      --surface: ${dl.surface};
      --raised: ${dl.raised};
      --ink: ${dl.ink};
      --ink2: ${dl.ink2};
      --muted: ${dl.muted};
      --rule: ${dl.rule};
      --rule-strong: ${dl.ruleStrong};
      --accent: ${dl.accent};
      --accent-ink: ${dl.accentInk};
      --accent-soft: ${dl.accentSoft};
      --link: ${dl.link};
      --code-bg: ${dl.codeBg};
      --code-ink: ${dl.codeInk};
      --svg-paper: ${dl.svgPaper};
      --svg-node: ${dl.svgNode};
      --svg-stroke: ${dl.svgStroke};
      --svg-accent: ${dl.svgAccent};
      --svg-accent-fill: ${dl.svgAccentFill};
    }

    html[data-theme="dark"] {
      color-scheme: dark;
      --bg: ${dd.bg};
      --surface: ${dd.surface};
      --raised: ${dd.raised};
      --ink: ${dd.ink};
      --ink2: ${dd.ink2};
      --muted: ${dd.muted};
      --rule: ${dd.rule};
      --rule-strong: ${dd.ruleStrong};
      --accent: ${dd.accent};
      --accent-ink: ${dd.accentInk};
      --accent-soft: ${dd.accentSoft};
      --link: ${dd.link};
      --code-bg: ${dd.codeBg};
      --code-ink: ${dd.codeInk};
      --svg-paper: ${dd.svgPaper};
      --svg-node: ${dd.svgNode};
      --svg-stroke: ${dd.svgStroke};
      --svg-accent: ${dd.svgAccent};
      --svg-accent-fill: ${dd.svgAccentFill};
    }

    * { box-sizing: border-box; }
    html, body {
      margin: 0;
      padding: 0;
      background: var(--bg);
      color: var(--ink);
      font-family: 'Geist', 'Noto Sans TC', 'PingFang TC', 'Microsoft JhengHei', -apple-system, BlinkMacSystemFont, sans-serif;
      font-size: 16px;
      line-height: 1.74;
      letter-spacing: 0;
      line-break: strict;
      -webkit-font-smoothing: antialiased;
      transition: background-color 160ms cubic-bezier(0.22, 1, 0.36, 1), color 160ms cubic-bezier(0.22, 1, 0.36, 1);
    }

    a { color: var(--link); text-decoration: none; }
    a:hover { text-decoration: underline; }

    button, input, select { font-family: inherit; }

    /* Quiet Chrome：頂部 56px 單細線導覽列，嚴格遵守 4px 網格 */
    .topbar {
      position: sticky;
      top: 0;
      z-index: 40;
      height: 56px;
      background: var(--surface);
      border-bottom: 1px solid var(--rule);
      display: flex;
      align-items: center;
      justify-content: space-between;
      gap: 16px;
      padding: 0 24px;
    }

    .brand {
      display: flex;
      align-items: baseline;
      gap: 12px;
      min-width: 0;
    }
    .brand-title {
      font-weight: 600;
      font-size: 15px;
      color: var(--ink);
      white-space: nowrap;
      letter-spacing: -0.01em;
    }
    .brand-sub {
      font-size: 12px;
      color: var(--muted);
      white-space: nowrap;
      padding-left: 12px;
      border-left: 1px solid var(--rule);
    }
    .palette-select {
      height: 32px;
      border: 1px solid var(--rule);
      background: var(--bg);
      color: var(--ink2);
      font-size: 12px;
      padding: 0 8px;
      border-radius: 4px;
      max-width: 236px;
      cursor: pointer;
    }
    .palette-select:focus { outline: 1px solid var(--accent); border-color: var(--accent); }

    /* 專刊 Masthead ＋ 不對稱 TL;DR 關鍵指標列（unslop + cjk.md） */
    .masthead {
      padding: 0 0 28px;
      margin: 0 0 36px;
      border-bottom: 1px solid var(--rule-strong);
    }
    .masthead-top {
      display: flex;
      align-items: flex-start;
      justify-content: space-between;
      gap: 24px;
      flex-wrap: wrap;
      margin-bottom: 24px;
    }
    .masthead-copy { flex: 1 1 520px; min-width: 0; }
    .masthead-kicker {
      font-size: 12px;
      font-weight: 600;
      color: var(--accent);
      margin-bottom: 8px;
    }
    .masthead-title {
      font-family: 'Noto Serif TC', 'Noto Sans TC', Georgia, serif;
      font-size: clamp(26px, 3vw, 34px);
      font-weight: 700;
      line-height: 1.28;
      letter-spacing: -0.015em;
      text-wrap: balance;
      margin: 0 0 12px;
      color: var(--ink);
    }
    .masthead-summary {
      margin: 0;
      max-width: 68ch;
      font-size: 15.5px;
      line-height: 1.7;
      color: var(--ink2);
    }
    .masthead-actions {
      display: flex;
      align-items: center;
      gap: 8px;
      flex-wrap: wrap;
      padding-top: 24px;
      flex-shrink: 0;
    }
    .btn-outline {
      appearance: none;
      height: 36px;
      border: 1px solid var(--rule-strong);
      background: var(--surface);
      color: var(--ink);
      font-size: 13px;
      font-weight: 500;
      padding: 0 14px;
      border-radius: 4px;
      cursor: pointer;
      white-space: nowrap;
      transition: border-color 160ms cubic-bezier(0.22, 1, 0.36, 1), background-color 160ms cubic-bezier(0.22, 1, 0.36, 1);
    }
    .btn-outline:hover { border-color: var(--accent); background: var(--raised); }
    .btn-accent {
      appearance: none;
      height: 36px;
      border: 1px solid var(--accent);
      background: var(--accent);
      color: var(--accent-ink);
      font-size: 13px;
      font-weight: 600;
      padding: 0 16px;
      border-radius: 4px;
      cursor: pointer;
      white-space: nowrap;
      transition: opacity 160ms cubic-bezier(0.22, 1, 0.36, 1);
    }
    .btn-accent:hover { opacity: 0.9; }
    .tldr-metrics {
      display: grid;
      grid-template-columns: 1.25fr 1fr 0.9fr 0.95fr;
      gap: 12px;
    }
    .metric-cell {
      background: var(--surface);
      border: 1px solid var(--rule);
      border-radius: 6px;
      padding: 12px 16px;
    }
    .metric-cell.metric-primary {
      background: var(--accent-soft);
      border-color: var(--rule-strong);
    }
    .metric-val {
      font-size: 20px;
      font-weight: 600;
      font-variant-numeric: tabular-nums;
      color: var(--ink);
      line-height: 1.25;
      margin-bottom: 4px;
    }
    .metric-primary .metric-val { color: var(--accent); }
    .metric-label {
      font-size: 12px;
      line-height: 1.45;
      color: var(--muted);
    }

    .tab-group, .segmented {
      display: inline-flex;
      align-items: center;
      background: var(--raised);
      border: 1px solid var(--rule);
      border-radius: 6px;
      padding: 2px;
      gap: 2px;
    }

    .tab-btn, .seg-btn {
      appearance: none;
      border: 0;
      background: transparent;
      color: var(--ink2);
      font-size: 13px;
      font-weight: 500;
      padding: 5px 12px;
      border-radius: 4px;
      cursor: pointer;
      white-space: nowrap;
    }
    .tab-btn:hover, .seg-btn:hover { color: var(--ink); }
    .tab-btn.is-active, .seg-btn.is-active {
      background: var(--surface);
      color: var(--ink);
      font-weight: 600;
      outline: 1px solid var(--rule-strong);
    }

    .topbar-right {
      display: flex;
      align-items: center;
      gap: 10px;
    }

    .mobile-toc-btn {
      display: none;
      appearance: none;
      border: 1px solid var(--rule-strong);
      background: var(--surface);
      color: var(--ink);
      font-size: 13px;
      padding: 5px 10px;
      border-radius: 6px;
      cursor: pointer;
    }

    /* 主分頁切換 */
    .view-panel[hidden] { display: none !important; }

    /* 導讀指南佈局 */
    .guide-shell {
      max-width: 1360px;
      margin: 0 auto;
      display: grid;
      grid-template-columns: 268px minmax(0, 1fr);
      gap: 32px;
      padding: 28px 24px 80px;
    }

    .toc-sidebar {
      position: sticky;
      top: 78px;
      align-self: start;
      max-height: calc(100vh - 98px);
      display: flex;
      flex-direction: column;
      background: var(--surface);
      border: 1px solid var(--rule);
      border-radius: 8px;
      padding: 14px 12px;
    }
    .toc-header {
      font-size: 12px;
      font-weight: 700;
      color: var(--muted);
      margin-bottom: 8px;
      padding: 0 6px;
    }
    .toc-filter {
      width: 100%;
      border: 1px solid var(--rule);
      background: var(--bg);
      color: var(--ink);
      border-radius: 5px;
      padding: 6px 10px;
      font-size: 13px;
      margin-bottom: 10px;
    }
    .toc-filter:focus { outline: 1px solid var(--accent); border-color: var(--accent); }
    .toc-nav {
      overflow-y: auto;
      display: flex;
      flex-direction: column;
      gap: 2px;
      padding-right: 4px;
    }
    .toc-link {
      display: block;
      font-size: 13px;
      line-height: 1.45;
      color: var(--ink2);
      padding: 5px 8px;
      border-radius: 4px;
      border-left: 2px solid transparent;
    }
    .toc-link:hover { background: var(--raised); color: var(--ink); text-decoration: none; }
    .toc-link.is-active {
      background: var(--accent-soft);
      color: var(--accent);
      border-left-color: var(--accent);
      font-weight: 600;
    }
    .toc-depth-3 { padding-left: 18px; font-size: 12.5px; color: var(--muted); }
    .toc-link[hidden] { display: none; }

    /* 導讀文章本體 */
    .guide-content {
      min-width: 0;
      max-width: 920px;
    }
    .guide-content h1 {
      font-size: clamp(26px, 3vw, 34px);
      font-weight: 600;
      line-height: 1.28;
      margin: 0 0 18px;
      letter-spacing: -0.02em;
    }
    .guide-content h2 {
      font-size: 22px;
      font-weight: 600;
      line-height: 1.35;
      text-wrap: balance;
      margin: 48px 0 16px;
      padding-bottom: 8px;
      border-bottom: 1px solid var(--rule-strong);
      scroll-margin-top: 76px;
    }
    .guide-content h3 {
      font-size: 18px;
      font-weight: 600;
      line-height: 1.4;
      text-wrap: balance;
      margin: 32px 0 12px;
      color: var(--ink);
      scroll-margin-top: 76px;
    }
    .guide-content em { font-style: normal; font-weight: 500; color: var(--ink); }
    .guide-content p { margin: 0 0 16px; color: var(--ink2); }
    .guide-content li { margin: 4px 0; color: var(--ink2); }
    .guide-content strong { color: var(--ink); font-weight: 600; }
    .guide-content hr { border: 0; border-top: 1px solid var(--rule); margin: 32px 0; }
    .guide-content blockquote {
      margin: 16px 0;
      padding: 12px 16px;
      background: var(--surface);
      border: 1px solid var(--rule);
      border-left: 3px solid var(--accent);
      border-radius: 6px;
      color: var(--ink2);
    }
    .guide-content blockquote p { margin: 0; }
    .guide-content code {
      font-family: 'Geist Mono', ui-monospace, "SF Mono", Menlo, Consolas, monospace;
      font-size: 0.87em;
      background: var(--code-bg);
      color: var(--code-ink);
      padding: 2px 6px;
      border-radius: 4px;
      border: 1px solid var(--rule);
    }

    .anchor-link {
      opacity: 0;
      margin-right: 6px;
      color: var(--muted);
      font-weight: 400;
      text-decoration: none !important;
    }
    h2:hover .anchor-link, h3:hover .anchor-link { opacity: 1; }

    /* 表格 */
    .table-wrap {
      width: 100%;
      overflow-x: auto;
      margin: 16px 0 22px;
      background: var(--surface);
      border: 1px solid var(--rule);
      border-radius: 8px;
    }
    .table-wrap table {
      width: 100%;
      border-collapse: collapse;
      font-size: 14px;
      line-height: 1.55;
    }
    .table-wrap th {
      text-align: left;
      background: var(--raised);
      color: var(--ink);
      font-weight: 600;
      padding: 10px 12px;
      border-bottom: 1px solid var(--rule-strong);
      white-space: nowrap;
    }
    .table-wrap td {
      padding: 8px 12px;
      border-bottom: 1px solid var(--rule);
      color: var(--ink2);
      vertical-align: top;
      font-variant-numeric: tabular-nums;
    }
    .table-wrap tr:last-child td { border-bottom: 0; }

    /* 程式碼區塊 */
    .code-block {
      margin: 14px 0 20px;
      background: var(--surface);
      border: 1px solid var(--rule);
      border-radius: 8px;
      overflow: hidden;
    }
    .code-toolbar, .diagram-toolbar {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 7px 12px;
      background: var(--raised);
      border-bottom: 1px solid var(--rule);
      font-size: 12px;
      color: var(--muted);
    }
    .code-block pre {
      margin: 0;
      padding: 14px 16px;
      overflow-x: auto;
      background: var(--code-bg);
    }
    .code-block pre code {
      border: 0;
      padding: 0;
      background: transparent;
      font-size: 13.5px;
      line-height: 1.55;
    }

    /* Mermaid 流程圖 */
    .diagram-figure {
      margin: 18px 0 26px;
      background: var(--surface);
      border: 1px solid var(--rule);
      border-radius: 8px;
      overflow: hidden;
    }
    .diagram-label { font-weight: 600; color: var(--ink2); }
    .diagram-actions { display: flex; gap: 6px; }
    .btn-subtle {
      appearance: none;
      border: 1px solid var(--rule-strong);
      background: var(--surface);
      color: var(--ink2);
      font-size: 12px;
      padding: 3px 9px;
      border-radius: 4px;
      cursor: pointer;
      text-decoration: none;
      display: inline-block;
    }
    .btn-subtle:hover { color: var(--ink); border-color: var(--accent); }
    .diagram-svg-host,
    .mermaid-host {
      padding: 20px 16px;
      overflow-x: auto;
      background: var(--svg-paper);
      display: flex;
      justify-content: flex-start;
      min-height: 80px;
    }
    .diagram-svg-host svg,
    .mermaid-host svg {
      max-width: 100%;
      height: auto;
    }
    .mermaid-src {
      margin: 0;
      padding: 14px 16px;
      background: var(--code-bg);
      color: var(--code-ink);
      font-size: 12.5px;
      line-height: 1.5;
      overflow-x: auto;
      border-top: 1px solid var(--rule);
    }
    .diagram-error {
      padding: 12px 14px;
      color: var(--accent);
      font-size: 13px;
      text-align: center;
    }

    /* 流程圖放大 Modal */
    .modal-backdrop {
      position: fixed;
      inset: 0;
      z-index: 90;
      background: rgba(15, 16, 18, 0.72);
      display: flex;
      align-items: center;
      justify-content: center;
      padding: 24px;
    }
    .modal-backdrop[hidden] { display: none !important; }
    .viewer-card { width: min(1400px, 96vw); height: 92vh; display: flex; flex-direction: column; }
    .viewer-tools { display: flex; align-items: center; gap: 6px; flex-wrap: wrap; }
    .viewer-tools .toc-filter { width: 220px; margin: 0; }
    .viewer-zoom-label { min-width: 44px; text-align: center; font-size: 12px; color: var(--ink2); font-variant-numeric: tabular-nums; }
    .viewer-stage { flex: 1; min-height: 0; overflow: hidden; position: relative; cursor: grab; background: var(--surface); touch-action: none; }
    .viewer-stage.is-dragging { cursor: grabbing; }
    .viewer-stage > svg { position: absolute; left: 0; top: 0; transform-origin: 0 0; max-width: none !important; min-width: 0 !important; width: auto; height: auto; }
    .viewer-stage svg .viewer-dim { opacity: 0.18; }
    .viewer-stage svg .viewer-hit { font-weight: 700; fill: var(--accent, var(--ink)) !important; }
    .viewer-hint { padding: 6px 14px; font-size: 12px; color: var(--muted); border-top: 1px solid var(--rule); }
    .modal-card {
      width: min(96vw, 1320px);
      max-height: 92vh;
      background: var(--surface);
      border: 1px solid var(--rule-strong);
      border-radius: 8px;
      display: flex;
      flex-direction: column;
      overflow: hidden;
    }
    .modal-head {
      display: flex;
      align-items: center;
      justify-content: space-between;
      padding: 10px 16px;
      background: var(--raised);
      border-bottom: 1px solid var(--rule);
      font-size: 14px;
      font-weight: 600;
    }
    .modal-body {
      padding: 20px;
      overflow: auto;
      background: var(--svg-paper);
      display: flex;
      justify-content: center;
      align-items: flex-start;
    }
    .modal-body svg {
      width: 100%;
      min-width: 720px;
      height: auto;
    }

    /* OpenAPI 檢視器頁籤 */
    .api-shell {
      display: flex;
      flex-direction: column;
      height: calc(100vh - 58px);
    }
    .api-toolbar {
      background: var(--surface);
      border-bottom: 1px solid var(--rule);
      padding: 8px 16px;
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      justify-content: space-between;
      gap: 10px;
    }
    .api-control-group {
      display: flex;
      flex-wrap: wrap;
      align-items: center;
      gap: 8px;
    }
    .control-label {
      font-size: 12px;
      font-weight: 600;
      color: var(--muted);
    }
    .api-frame-wrap {
      flex: 1 1 auto;
      min-height: 0;
      position: relative;
      background: var(--bg);
    }
    #api-frame {
      width: 100%;
      height: 100%;
      border: 0;
      display: block;
      background: var(--bg);
    }

    @media (max-width: 960px) {
      .brand-sub { display: none; }
      .palette-select { max-width: 170px; }
      .tldr-metrics { grid-template-columns: 1fr 1fr; }
      .mobile-toc-btn { display: inline-block; }
      .guide-shell {
        grid-template-columns: 1fr;
        padding: 18px 14px 60px;
      }
      .toc-sidebar {
        position: static;
        max-height: 320px;
        display: none;
      }
      .toc-sidebar.is-open { display: flex; }
      .topbar { flex-wrap: wrap; height: auto; padding: 10px 12px; }
      .api-shell { height: calc(100vh - 96px); }
    }
  </style>
</head>
<body>
  <header class="topbar">
    <div class="brand">
      <span class="brand-title">Auth Platform 文件中心</span>
      <span class="brand-sub">OAuth 2.1 / OIDC 導讀與 OpenAPI 契約</span>
    </div>

    <div class="tab-group" role="tablist" aria-label="文件模式切換">
      <button type="button" class="tab-btn is-active" data-tab="guide" role="tab" aria-selected="true">平台導讀指南</button>
      <button type="button" class="tab-btn" data-tab="states" role="tab" aria-selected="false">狀態機總覽</button>
      <button type="button" class="tab-btn" data-tab="c4" role="tab" aria-selected="false">C4 架構</button>
      <button type="button" class="tab-btn" data-tab="api" role="tab" aria-selected="false">API 規格 (OpenAPI)</button>
    </div>

    <div class="topbar-right">
      <button type="button" class="mobile-toc-btn" id="mobile-toc-toggle">目錄</button>
      ${paletteSelectHtml}
      <div class="segmented" role="group" aria-label="色彩主題">
        <button type="button" class="seg-btn" data-theme-pref="system">系統</button>
        <button type="button" class="seg-btn" data-theme-pref="light">淺色</button>
        <button type="button" class="seg-btn" data-theme-pref="dark">深色</button>
      </div>
    </div>
  </header>

  <main>
    <!-- 導讀指南 -->
    <section id="view-guide" class="view-panel">
      <div class="guide-shell">
        <aside class="toc-sidebar" id="toc-sidebar" aria-label="文件目錄">
          <div class="toc-header">章節目錄（含 ${diagramCount} 張流程圖）</div>
          <input type="search" class="toc-filter" id="toc-filter" placeholder="篩選章節或關鍵字…" aria-label="篩選章節" />
          <nav class="toc-nav" id="toc-nav">
            ${tocHtml}
          </nav>
        </aside>
        <article class="guide-content" id="guide-content">
          ${tldrHeroHtml}
          ${guideHtml}
        </article>
      </div>
    </section>

    <!-- 狀態機總覽 -->
    <section id="view-states" class="view-panel" hidden>
      <div class="guide-shell">
        <aside class="toc-sidebar" id="states-toc-sidebar" aria-label="狀態機目錄">
          <div class="toc-header">狀態機目錄（含 ${statesDiagramCount} 張狀態機圖）</div>
          <input type="search" class="toc-filter" id="states-toc-filter" placeholder="篩選狀態機或關鍵字…" aria-label="篩選狀態機" />
          <nav class="toc-nav" id="states-toc-nav">
            ${statesTocHtml}
          </nav>
        </aside>
        <article class="guide-content" id="states-content">
          ${statesMastheadHtml}
          ${statesHtml}
        </article>
      </div>
    </section>

    <!-- C4 架構 -->
    <section id="view-c4" class="view-panel" hidden>
      <div class="guide-shell">
        <aside class="toc-sidebar" id="c4-toc-sidebar" aria-label="C4 架構目錄">
          <div class="toc-header">C4 架構目錄（含 ${c4DiagramCount} 張圖）</div>
          <input type="search" class="toc-filter" id="c4-toc-filter" placeholder="篩選架構圖或關鍵字…" aria-label="篩選架構圖" />
          <nav class="toc-nav" id="c4-toc-nav">
            ${c4TocHtml}
          </nav>
        </aside>
        <article class="guide-content" id="c4-content">
          ${c4MastheadHtml}
          ${c4Html}
        </article>
      </div>
    </section>

    <!-- OpenAPI 檢視器 -->
    <section id="view-api" class="view-panel" hidden>
      <div class="api-shell">
        <div class="api-toolbar">
          <div class="api-control-group">
            <span class="control-label">服務規格</span>
            <div class="segmented" id="spec-selector" role="group" aria-label="選擇 API 服務">
              <button type="button" class="seg-btn is-active" data-spec="all">全部服務合併</button>
              <button type="button" class="seg-btn" data-spec="member">Member API</button>
              <button type="button" class="seg-btn" data-spec="auth">Auth Server</button>
              <button type="button" class="seg-btn" data-spec="developer">Developer API</button>
              <button type="button" class="seg-btn" data-spec="admin">Admin API</button>
            </div>
          </div>

          <div class="api-control-group">
            <span class="control-label">檢視引擎</span>
            <div class="segmented" id="engine-selector" role="group" aria-label="選擇 OpenAPI UI 引擎">
              <button type="button" class="seg-btn is-active" data-engine="scalar">Scalar</button>
              <button type="button" class="seg-btn" data-engine="redoc">Redoc</button>
              <button type="button" class="seg-btn" data-engine="elements">Stoplight Elements</button>
              <button type="button" class="seg-btn" data-engine="rapidoc">RapiDoc</button>
              <button type="button" class="seg-btn" data-engine="swagger">Swagger UI</button>
            </div>
            <button type="button" class="btn-subtle" id="download-openapi-json">下載 JSON</button>
          </div>
        </div>

        <div class="api-frame-wrap">
          <iframe id="api-frame" title="OpenAPI 規格檢視器"></iframe>
        </div>
      </div>
    </section>
  </main>

  <div class="modal-backdrop" id="diagram-modal" hidden>
    <div class="modal-card" role="dialog" aria-modal="true" aria-labelledby="modal-title">
      <div class="modal-head">
        <span id="modal-title">流程圖放大檢視</span>
        <button type="button" class="btn-subtle" id="modal-close">關閉</button>
      </div>
      <div class="modal-body" id="modal-body"></div>
    </div>
  </div>

  <div class="modal-backdrop" id="viewer-modal" hidden>
    <div class="modal-card viewer-card" role="dialog" aria-modal="true" aria-labelledby="viewer-title">
      <div class="modal-head">
        <span id="viewer-title">互動檢視</span>
        <div class="viewer-tools">
          <input type="search" id="viewer-search" class="toc-filter" placeholder="搜尋節點或關鍵字…" aria-label="搜尋圖中文字" />
          <button type="button" class="btn-subtle" id="viewer-zoom-out" aria-label="縮小">−</button>
          <span id="viewer-zoom-label" class="viewer-zoom-label">100%</span>
          <button type="button" class="btn-subtle" id="viewer-zoom-in" aria-label="放大">＋</button>
          <button type="button" class="btn-subtle" id="viewer-fit">符合視窗</button>
          <button type="button" class="btn-subtle" id="viewer-close">關閉</button>
        </div>
      </div>
      <div class="viewer-stage" id="viewer-stage" tabindex="0"></div>
      <div class="viewer-hint">滾輪縮放 · 拖曳平移 · 雙擊重設 · 輸入關鍵字聚焦節點 · Esc 關閉</div>
    </div>
  </div>

  <script id="openapi-bundle" type="application/json">${bundleJson}</script>
  <script id="theme-catalog" type="application/json">${themeCatalogJson}</script>

  <script>
    (${clientRuntime.toString()})();
  </script>
</body>
</html>
`;
}

function main() {
  const cli = parseCliArgs(process.argv.slice(2));
  if (cli.listThemes) {
    console.log('可用 /to-html 亮暗雙主題配色清單（共 30 組，預設 #1）：');
    for (const t of THEMES) {
      console.log(`  #${String(t.id).padStart(2, '0')} [${t.slug}] ${t.name} (${t.category}) — 亮:${t.lightName} / 深:${t.darkName}`);
    }
    return;
  }

  const defaultTheme = resolveTheme(cli.themeInput);

  if (!fs.existsSync(GUIDE_MD_PATH)) {
    throw new Error(`找不到導讀來源檔案：${GUIDE_MD_PATH}`);
  }
  if (!fs.existsSync(STATE_MACHINES_MD_PATH)) {
    throw new Error(`找不到狀態機來源檔案：${STATE_MACHINES_MD_PATH}`);
  }
  if (!fs.existsSync(API_SCENARIOS_MD_PATH)) {
    throw new Error(`找不到 API 使用場景來源檔案：${API_SCENARIOS_MD_PATH}`);
  }

  const loadedServices = SERVICE_SPECS.map((svc) => {
    const filePath = path.join(SPECS_DIR, svc.file);
    if (!fs.existsSync(filePath)) {
      throw new Error(`找不到 OpenAPI 規格檔：${filePath}`);
    }
    const raw = fs.readFileSync(filePath, 'utf8');
    const spec = yaml.load(raw);
    return { ...svc, spec };
  });

  const apiScenariosDescription = fs.readFileSync(API_SCENARIOS_MD_PATH, 'utf8');
  const mergedSpec = mergeOpenApiSpecs(loadedServices, apiScenariosDescription);
  const mergedYamlHeader =
    '# 此檔案由 scripts/build-docs.mjs 自動合併 4 個微服務 OpenAPI 規格產出，請勿手動編輯。\n' +
    '# 若需更新請編輯 identity-api-v1.yaml / auth-server-v1.yaml / developer-api-v1.yaml / admin-api-v1.yaml 後執行 npm run docs:build。\n';
  const mergedYamlContent = mergedYamlHeader + yaml.dump(mergedSpec, { noRefs: true, lineWidth: 120 });
  fs.writeFileSync(OUTPUT_MERGED_YAML_PATH, mergedYamlContent, 'utf8');

  const mdSource = fs.readFileSync(GUIDE_MD_PATH, 'utf8');
  const { bodyHtml, toc, diagramCount, embeddedDiagramCount, docTitle, docSummaryHtml } = renderGuideMarkdown(mdSource);

  const statesMdSource = fs.readFileSync(STATE_MACHINES_MD_PATH, 'utf8');
  const statesRes = renderGuideMarkdown(statesMdSource, { slugPrefix: 'sm-', idPrefix: 'sm' });

  const c4Parts = C4_FILES.map((f) => {
    const fp = path.join(C4_DIR, f);
    if (!fs.existsSync(fp)) throw new Error(`找不到 C4 來源檔案：${fp}`);
    return fs.readFileSync(fp, 'utf8').replace(/^# /m, '## ');
  });
  const c4MdSource =
    '# Auth Platform C4 架構模型\n\n' +
    '> **一句話定位**：以 C4 model 呈現 Auth Platform 的系統脈絡、容器、`identity-api` 元件、OAuth 授權動態流程與 docker compose 部署；來源為 `docs/architecture/c4-*.md`。\n\n' +
    c4Parts.join('\n\n');
  const c4Res = renderGuideMarkdown(c4MdSource, { slugPrefix: 'c4-', idPrefix: 'c4', interactive: C4_FILES.map((f) => f.replace(/\.md$/, '')) });

  const { totalPaths, totalOps } = countSpecStats(mergedSpec);

  const specsMap = { all: mergedSpec };
  for (const svc of loadedServices) {
    specsMap[svc.key] = svc.spec;
  }

  const finalHtml = buildHtmlDocument({
    guideHtml: bodyHtml,
    toc,
    diagramCount,
    embeddedDiagramCount,
    docTitle,
    docSummaryHtml,
    statesHtml: statesRes.bodyHtml,
    statesToc: statesRes.toc,
    statesDiagramCount: statesRes.diagramCount,
    statesEmbeddedDiagramCount: statesRes.embeddedDiagramCount,
    statesTitle: statesRes.docTitle,
    statesSummaryHtml: statesRes.docSummaryHtml,
    c4Html: c4Res.bodyHtml,
    c4Toc: c4Res.toc,
    c4DiagramCount: c4Res.diagramCount,
    c4Title: c4Res.docTitle,
    c4SummaryHtml: c4Res.docSummaryHtml,
    specsMap,
    totalPaths,
    totalOps,
    defaultTheme,
  });

  // 寫入前驗證內嵌非 JSON <script> 區塊語法正確（防止 </script> 提前閉合或轉義錯誤）
  const inlineScripts = [...finalHtml.matchAll(/<script(?![^>]*type="application\/json")>([\s\S]*?)<\/script>/g)];
  if (inlineScripts.length !== 2) {
    throw new Error(`預期應有 2 個執行腳本區塊，實際為 ${inlineScripts.length}`);
  }
  for (const [, code] of inlineScripts) {
    new Function(code);
  }

  fs.mkdirSync(path.dirname(cli.outPath), { recursive: true });
  fs.writeFileSync(cli.outPath, finalHtml, 'utf8');

  console.log(`已產出合併規格: ${path.relative(ROOT_DIR, OUTPUT_MERGED_YAML_PATH)} (paths: ${totalPaths}, ops: ${totalOps})`);
  console.log(
    `已產出整合網頁: ${cli.outPath} (${(Buffer.byteLength(finalHtml, 'utf8') / 1024).toFixed(1)} KB, theme: #${defaultTheme.id} ${defaultTheme.name}, guide: ${embeddedDiagramCount}/${diagramCount} inline SVG / ${toc.length} toc, states: ${statesRes.embeddedDiagramCount}/${statesRes.diagramCount} inline SVG / ${statesRes.toc.length} toc)`
  );
}

main();
