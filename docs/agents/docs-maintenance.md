# 文件、流程圖與整合 HTML 維護

流程圖、狀態機圖與整合 HTML 一律由「Markdown + 腳本」產生。只編輯來源檔，再重新建置。

## 來源檔

| 內容 | 來源檔 |
|---|---|
| `docs/diagrams/*.svg` 的圖面內容 | 下方對應的 `scripts/generate-*-diagrams.mjs`（圖的內容寫在腳本裡） |
| 平台導讀與使用場景 | `docs/auth-platform-guide.md` |
| 狀態機總覽（整合 HTML 的「狀態機總覽」分頁，對應 `sm-*.svg` 與 `09-admin-status-state-machine.svg`） | `docs/state-machines.md` |
| 各服務 OpenAPI 3.0 規格 | `docs/specs/identity-api-v1.yaml`、`auth-server-v1.yaml`、`developer-api-v1.yaml`、`admin-api-v1.yaml` |
| 「全部服務合併」的 API 使用場景（嵌入 `auth-platform-all-v1.yaml` 的 `info.description`） | `docs/specs/api-scenarios.md` |

`auth-platform-guide.md` 沿用 `/to-html` 規範：首行 `# Title` 與 `> **一句話定位**：` 會抽為頁頂 Masthead；`mermaid` 區塊以 `<!-- diagram: <id> | <說明> -->` 對應預產 SVG，沒對應的由 Mermaid 渲染。

## 產出腳本（禁止繞過）

| 腳本 | 產出 |
|---|---|
| `scripts/generate-guide-diagrams.mjs` | `01`～`08`、`10` |
| `scripts/generate-state-diagrams.mjs` | `sm-01`～`sm-11`、`09` |
| `scripts/generate-c4-diagrams.mjs` | `c4-01`～`c4-06` |
| `scripts/build-docs.mjs`、`scripts/docs-themes.mjs` | 合併 OpenAPI、整合 HTML 與 30 組亮／暗配色 |

新增或更新圖表時依 `diagram-design` skill 規範，使用 CSS 變數且無陰影，並通過 `verify_geometry.py`，結果須為 `0 finding(s)`。

## 重新建置

- `npm run docs:build`：重產 SVG、合併 OpenAPI、編譯整合 HTML。
- `npm run docs:diagrams`：只重產 SVG。
- `node scripts/build-docs.mjs --list-themes`：列出配色。
- `node scripts/build-docs.mjs --theme <id|slug|名稱> [--out <路徑>]`：指定預設配色或輸出位置。
