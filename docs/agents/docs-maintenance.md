# 文件、流程圖與整合 HTML 維護

先改來源檔，再執行指令重新產生；產出物一律不手改。

| 要改的內容 | 來源檔 | 產出物 |
|---|---|---|
| 平台導讀與使用場景 | `docs/auth-platform-guide.md` | 整合 HTML |
| 狀態機總覽 | `docs/state-machines.md` | 整合 HTML |
| C4 架構說明 | `docs/architecture/c4-*.md` | 整合 HTML |
| 各服務 API | `docs/specs/` 的 `identity-api-v1.yaml`、`auth-server-v1.yaml`、`developer-api-v1.yaml`、`admin-api-v1.yaml` | `docs/specs/auth-platform-all-v1.yaml`、整合 HTML |
| 「全部服務合併」的 API 使用場景 | `docs/specs/api-scenarios.md` | 同上 |
| 導讀的圖 `01`～`08`、`10` | `scripts/generate-guide-diagrams.mjs` | `docs/diagrams/*.svg` |
| 狀態機的圖 `sm-*`、`09` | `scripts/generate-state-diagrams.mjs` | `docs/diagrams/*.svg` |
| C4 的圖 `c4-*` | `scripts/generate-c4-diagrams.mjs` | `docs/diagrams/*.svg` |
| C4 互動圖 | `docs/architecture/archify/*.json` | `docs/diagrams-interactive/*.html` |

整合 HTML 為 `docs/auth-platform-spec-guide.html`。

## 改圖

- Markdown 裡標了 `<!-- diagram: <id> | <說明> -->` 的 `mermaid` 區塊，畫面顯示的是同名的預產 SVG。**只改 `mermaid` 不會改到圖**，要連同上表的產圖腳本一起改。沒有對應 SVG 的才由 Mermaid 渲染。
- 靜態圖依 `diagram-design` skill 規範，使用 CSS 變數且無陰影，並通過該 skill 的 `scripts/verify_geometry.py`，結果須為 `0 finding(s)`。
- 互動圖用 `archify` skill。

## 改導讀

`auth-platform-guide.md` 的首行 `# Title` 與 `> **一句話定位**：` 會抽為頁頂 Masthead，須保留（`/to-html` 規範）。

## 重新產生

- `npm run docs:build`：重產 SVG、合併 OpenAPI、編譯整合 HTML；只要 SVG 時用 `npm run docs:diagrams`。
- `npm run docs:interactive`：重產互動圖。`docs:build` 不含這一步，改了互動圖要先跑它。
- 換配色：`node scripts/build-docs.mjs --list-themes` 列出，`--theme <id|slug|名稱> [--out <路徑>]` 指定。
