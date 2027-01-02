# 統一身分與授權平台 (Auth Platform)

統一身分與授權平台（`auth-platform`）是遵循現代 **OAuth 2.1** 與 **OpenID Connect (OIDC)** 核心規範所建構之高安全性、雲原生身分識別中心（Identity Provider, IdP）與微服務授權平台。

本專案支援全生命週期身分與權限管理：包含自然人會員中心（SSO 單點登入）、公開授權伺服器（PKCE、JWKS、權杖輪替）、開發者自助服務控制台（Dogfooding 登入、應用管理、雙金鑰平滑輪替）、無固定 IP 伺服器對伺服器（S2S HMAC 簽章驗證）、以及系統管理員全域審查與緊急斷路器。

---

## 專案服務拓撲 (System Architecture & Topology)

本專案採用現代解耦之多服務架構，`docker-compose.yml` 共啟動 **10 個容器**（`postgres`、`mailpit`、`smspit`、`openldap`、3 個後端 API、3 座前端 SPA）。下表列出主要模組：

| 服務模組 | 容器名稱 | 公開埠號 / 模擬網域 | 技術棧 | 職責與架構邊界 |
|---|---|---|---|---|
| **核心資料庫** | `postgres` | `5432` | PostgreSQL 16 | 實體共享資料庫，各服務獨立維護 Migration 歷程表記錄；內建防篡改觸發器。 |
| **會員中心** | `identity-api`<br>`member-web` | **`8080`**<br>`member.1111.com.tw:8080` | .NET 10 Web API<br>Vue 3 + Tailwind + Nginx | 自然人註冊、Email 驗證、防暴力破解退避與停用、密碼重設；核發主網域 SSO Cookie。 |
| **授權中心** | 併入 `identity-api`（ADR 0013） | **`8091`**<br>`auth.1111.com.tw:8091` | OpenIddict + .NET 10 | OAuth 2.1 發號核心：強制 PKCE、JWKS 非對稱驗證、換票、Refresh Token 輪替、UserInfo。與會員中心同一個服務、同一個程序，另開 8091 埠供對外的 auth 網域使用。 |
| **開發者後台** | `developer-api`<br>`developer-web` | **`8092`**<br>`developer.1111.com.tw:8092` | .NET 10 Web API<br>Vue 3 + shadcn-vue + Nginx | 應用專案 CRUD (Application Ownership)、OAuth 客戶端設定、雙金鑰過渡輪替、API 金鑰、HMAC-SHA256 請求簽章驗證中介軟體（`apps/developer-api/Security/Hmac/`）。 |
| **管理後台** | `admin-api`<br>`admin-web` | **`8093`**<br>`admin.1111.com.tw:8093` | .NET 10 Web API<br>Vue 3 + shadcn-vue + Nginx | 限定 `role: admin` 或 `super_admin` 存取（管理員人事異動僅限已啟用 2FA 的 `super_admin`），全域應用審核、一鍵斷路器 (Circuit Breaker)、不可篡改 Audit Log。 |
| **員工目錄** | `openldap` | 不對主機開 port（內部 `ldaps://openldap:636`） | Debian trixie slapd ＋ ppm（`tools/openldap`） | 員工帳號的密碼與密碼政策；`identity-api` 以 LDAPS 連接（登入、改密碼、重設密碼）。 |
| **共用程式庫** | `apps/auth-shared` | *(Class Library)* | .NET 10 (LTS) | 共享 OpenIddict 資料模型、應用專案狀態與緊急斷路器（`ApplicationCircuitBreaker`）。 |

---

## 核心安全亮點 (Security & Architectural Highlights)

1. **OAuth 2.1 PKCE 強制**：
   - 僅允許 `code_challenge_method=S256`，嚴格校驗 `code_verifier`；全面廢除 Implicit 模式與密碼模式。
2. **主網域免密單點登入 (Silent SSO)**：
   - 授權中心已併入 `identity-api`（ADR 0013），直接以同一個 Cookie 方案驗證 Session 與 `SecurityStamp`；`developer-api` 與 `admin-api` 透過共用 ASP.NET Core Data Protection 金鑰目錄與應用名稱解密主網域 Session Cookie，達成跨站免密無縫單點登入。
3. **5 分鐘加密 Consent Ticket 防竄改**：
   - 第三方應用需會員手動同意時，Auth Server 將授權上下文加密封裝為短效、單次使用的 `consent_id`，302 跳轉至 Vue SPA。Scopes 嚴格限定只能縮減不可擴張。
4. **Refresh Token Rotation (RTR) 輪替攻防**：
   - Access Token 為短效 15 分鐘 RS256 JWT；Refresh Token 為 30 天滑動效期。每次換票舊 Token 立即失效；若偵測到重放舊 Token，系統自動觸發**「授權家族全面撤銷 (Family Revocation)」**。
5. **雲端無固定 IP 伺服器對伺服器 (S2S) 防護**：
   - 支援 Client Credentials Grant 換票。
   - 支援 API Key（前綴 `ak_live_...` / `ak_test_...`）搭配 **HMAC-SHA256 請求簽章**（Method + Path + Timestamp ±5m 防重放 + Body 雜湊防竄改，採固定時間比對防時序攻擊）。
6. **一鍵緊急斷路器 (Circuit Breaker) 與不可篡改 Audit Log**：
   - 管理員停用涉嫌濫用之 App 時，單一資料庫交易內列級鎖定，並整批撤銷該 App 所有 Token、授權紀錄與 API Key。
   - PostgreSQL 觸發器保證 `audit_logs` 表嚴禁任何 `UPDATE`、`DELETE` 或 `TRUNCATE`，杜絕銷毀證據可能。

---

## 快速上手 (Quick Start)

### 方式 A：Docker Compose 一鍵啟動全套服務（推薦）

專案根目錄已配置好全部容器編排、健康檢查與 Data Protection 金鑰持久化：

```bash
# 啟動全部 10 個容器（PostgreSQL、Mailpit、SMSpit、OpenLDAP、3 個後端 API、3 座前端 SPA）
docker compose up -d --build

# 檢查所有服務運行狀態與健康指標
docker compose ps
```

#### 主機埠號與網段

同一台機器要跑多套（例如多個 worktree）時，以下列變數換掉主機埠號，並以 `AUTH_NET_PREFIX`（只填前三段）換網段、以 `-p` 換專案名稱。未設定即為預設值；容器內埠號不變。

| 變數 | 預設 | 變數 | 預設 |
|---|---|---|---|
| `MEMBER_PORT` | 8080 | `MAILPIT_PORT` | 8025 |
| `AUTH_PORT` | 8091 | `MAILPIT_SMTP_PORT` | 1025 |
| `DEVELOPER_PORT` | 8092 | `SMSPIT_PORT` | 8026 |
| `ADMIN_PORT` | 8093 | `DEMO_HUB_PORT`（demo 覆寫檔） | 8094 |

`AUTH_PORT` 會一併改變 issuer，前端映像需以 `--build` 重建。

#### OpenLDAP（員工目錄）

- 首次啟動自動產生自建 CA 與服務帳號密碼到 volume；要指定密碼時設 `LDAP_SERVICE_PASSWORD`（每次啟動生效）。
- 更換服務帳號密碼（例如外洩）：每次啟動都以 volume 內的檔案覆寫目錄裡的密碼，**用 `ldapmodify` 改的值重啟後會還原成舊密碼**。改用下列任一方式：
  - 設新的 `LDAP_SERVICE_PASSWORD` 後執行 `docker compose up -d openldap`。
  - 未使用該變數時，刪除密碼檔後重啟，會產生新的亂數密碼：`docker compose exec openldap rm -f /ldap-client/service-password && docker compose restart openldap`
- 維運操作只在容器內進行，沒有管理密碼：`docker compose exec openldap ldapsearch -Q -Y EXTERNAL -H ldapi:/// -b dc=auth,dc=1111,dc=com.tw`
- `cn=config` 每次啟動由映像重建，容器內手動改的設定不會保留。政策與基礎條目只在資料 volume 為空時寫入，之後改 `data.ldif` 不會套用到既有資料。
- 備份（與 PostgreSQL 備份同時間點）：`docker compose exec -T openldap slapcat -n 1 > ldap.ldif`
- 還原：移除 openldap 容器與資料 volume 後執行還原。**不可用 `docker compose down -v`**，它會連 PostgreSQL 與金鑰的 volume 一起刪掉。

  ```bash
  docker compose rm -sf openldap
  docker volume rm <專案>_ldap-data
  docker compose run --rm -T openldap restore /dev/stdin < ldap.ldif
  docker compose up -d openldap
  ```

  備份檔含密碼雜湊，須比照機密保管。還原中途被強制終止時 openldap 會拒絕啟動，請從移除 volume 那步重做。

啟動完成後，各站預設存取位址（可透過 `--resolve` 或在 `/etc/hosts` 指向 `127.0.0.1` 訪問）：
- 會員中心：`http://member.1111.com.tw:8080`
- 授權伺服器：`http://auth.1111.com.tw:8091`
- 開發者後台：`http://developer.1111.com.tw:8092`
- 管理後台：`http://admin.1111.com.tw:8093`

---

### 方式 B：本機開發與測試

#### 先決條件
- **.NET 10 SDK** (LTS)
- **Node.js 20+** 與 **npm**
- **Docker**（供 BDD 測試套件啟動 Testcontainers 測試資料庫與 OpenLDAP）
- **libldap 2.6**（`libldap2`；Directory 情境在主機上連 OpenLDAP）
- Directory 情境預設依 worktree 路徑錯開 100 個連續主機埠（26000–31999 區段，預設值仍可能相撞）；部署情境（`@slow`）另使用網段 `10.201.120.0/24`、`10.201.121.0/24`，部署情境會建置映像。可用 `dotnet test --filter "Category!=deployment"` 略過
- 多個 worktree 同時跑測試時，**必須**以 `LDAP_TEST_PORT_BASE` 指定起始埠（使用該埠起算 100 埠），並以 `LDAP_TEST_NET_PREFIX_1`、`LDAP_TEST_NET_PREFIX_2`（只填前三段）換網段

#### 執行全套自動化 BDD 測試
整合測試採用最高測試接縫（Single High Seam Policy），透過 Testcontainers 自動拉起真實 PostgreSQL 容器驗證業務情境：

```bash
dotnet test AuthPlatform.slnx -m:1
```

測試專案與服務的對應：

| 測試專案 | 測的服務 | 案例範圍 |
|---|---|---|
| `tests/IdentityApi.Tests` | `identity-api` | 會員中心（註冊、登入、二階段驗證、編輯資料、登出所有裝置、已連結應用程式）＋授權中心（`Features/OAuth/`：授權、換票、UserInfo、同意頁、撤銷） |
| `tests/DeveloperApi.Tests` | `developer-api` | 應用專案、OAuth Client 設定與 Secret 輪替、API Key |
| `tests/AdminApi.Tests` | `admin-api` | 管理員審核、停權斷路器、稽核紀錄 |
| `tests/DemoHub.Tests` | `demo-hub` | 示範站台代稱唯一鍵衝突與錯誤回應 `traceId` |
| `tests/E2E.Tests` | 三個服務一起 | 跨服務旅程：開發者申請串接、會員同意取得 email 與 nickname |

> **環境安全說明**：`Email:Provider=Logging` 與 `Sms:Provider=Logging` 僅於 `Development` 環境生效；非開發環境（如 `Production`／`Staging`）若設定為 `Logging`，系統會自動改用 `SmtpEmailSender`／`MitakeSmsSender` 並記錄一筆 Warning 日誌。

#### 執行全鏈路端到端 Smoke Test
在 Docker Compose 啟動狀態下，直接執行全流程自動化煙霧測試腳本（模擬真實註冊 ➔ 登入 ➔ 建立 App（待審）➔ 管理員核准 ➔ PKCE 授權 ➔ Consent ➔ 換票 ➔ UserInfo ➔ HMAC 簽章 ➔ 斷路切斷 ➔ 觸發器防篡改）：

```bash
./scripts/oauth-smoke-test.sh
./scripts/phase3-smoke-test.sh   # 預設限流下與上一支請間隔 1 分鐘（註冊每 IP 每 60 秒限 5 次）
```

另有兩支只測會員中心的腳本：`./scripts/smoke-test.sh`（Email 註冊、登入、改密碼、重設密碼）與 `./scripts/sms-smoke-test.sh`（Smspit 簡訊與手機登入，另需 `jq`、`shuf`）。`phase3-smoke-test.sh` 會用完忘記密碼的限流額度（放寬為 1000 的隔離環境也一樣），接著跑 `smoke-test.sh` 或重跑前請間隔 1 分鐘。

四支腳本未設定任何變數時連預設埠（8080、8091～8093、8025、8026），會在該環境留下測試帳號。若要在下方隔離環境執行煙霧測試，先設定 `E2E_COMPOSE_PROJECT` 與六個 `E2E_*_PORT`（設定 `E2E_COMPOSE_PROJECT` 時六個埠號缺一即中止；四支都會先檢查 compose 專案與目標埠號一致），且 `phase3-smoke-test.sh` 須加上 `RATE_LIMIT_PERMIT=1000`（e2e 放寬限流為 1000）。

設定 `E2E_COMPOSE_PROJECT` 時，腳本忽略外部的 `MAILPIT_API_URL`、`SMSPIT_API_URL`、`MEMBER_PORT`、`AUTH_PORT`、`DEVELOPER_PORT`、`ADMIN_PORT`，只依 `E2E_*_PORT` 連線。

`sms-smoke-test.sh` 每次由會員 API 發送 2 封簡訊驗證碼；預設每 IP 每日上限 20 封，一般環境一天約可執行 10 次（隔離環境放寬為 1000）。

#### 執行瀏覽器端到端測試（Playwright）

在**隔離的 compose 專案**上執行，避免污染平常使用的資料。`E2E_COMPOSE_PROJECT` 與六個 `E2E_*_PORT` 全部必填，請挑未被占用的埠。`docker-compose.e2e.yml` 需 Docker Compose 2.24 以上。

Playwright 載入設定時會檢查，符合下列任一條件就在送出請求前中止（`--list`、UI 模式與 IDE 的測試清單也一樣要先設定）：

- 上述變數缺任何一個
- 專案名稱是主環境的 `auth-platform`
- 埠號是主環境預設值（8080、8091～8093、8025、8026）
- 埠號不是 1～65535 的數字
- 埠號彼此重複

```bash
# 手動指定一組隔離環境，或依單號產生：eval "$(scripts/tickets/env.sh <單號>)"
export E2E_COMPOSE_PROJECT=auth-e2e
export E2E_MEMBER_PORT=9500 E2E_AUTH_PORT=9501 E2E_DEVELOPER_PORT=9502 E2E_ADMIN_PORT=9503
export E2E_MAILPIT_PORT=9504 E2E_SMSPIT_PORT=9505
export AUTH_NET_PREFIX=10.201.113   # 與一般啟動的那套（10.201.112）分開
docker compose -p "$E2E_COMPOSE_PROJECT" -f docker-compose.yml -f docker-compose.e2e.yml up -d --build --wait
npm run test:e2e
docker compose -p "$E2E_COMPOSE_PROJECT" -f docker-compose.yml -f docker-compose.e2e.yml down -v --rmi local
```

> **來源 IP 與網段**：`docker-compose.yml` 給三個前端 nginx 固定 IP，`identity-api`／`developer-api`／`admin-api` 只信任它們轉送的 `X-Forwarded-For`（登入退避、限流、稽核都依此）。網段預設 `10.201.112.0/24`，可用 `AUTH_NET_PREFIX` 更換。從舊版升級時，先執行一次 `docker compose down`（不加 `-v`，資料保留）讓網路以新網段重建。部署到其他環境時，`Auth:TrustedProxies` 只填實際的反向代理位址。
>
> 跑 e2e 時**不要**設定 `MEMBER_PORT`、`AUTH_PORT`、`DEVELOPER_PORT`、`ADMIN_PORT`：e2e 只用 `E2E_*` 換主機埠，瀏覽器內的網址與 issuer 須維持 8080／8091～8093。

#### 錄製使用場景操作影片（Playwright + DemoHub）

若需產出 6 支跨角色端到端操作影片（`.webm`，1280×720）與離線展示總覽頁，須在既有隔離環境變數之外額外設定 `E2E_DEMO_HUB_PORT`（`scripts/tickets/env.sh <單號>` 會一併輸出），並疊加 `docker-compose.record.yml` 啟動 `demo-hub`：

- `E2E_DEMO_HUB_PORT` 必填、須為 `1～65535` 整數、不可為預設 demo 埠 `8094`，且不可與上述 6 個 `E2E_*_PORT` 重複；`playwright.record.config.ts` 載入時若不符即在送出任何請求前中止。

```bash
# 產生隔離環境變數（含 E2E_DEMO_HUB_PORT），或手動 export
eval "$(scripts/tickets/env.sh <單號>)"

# 啟動隔離錄影環境（疊加 demo-hub 與測試用 Redirect URI 設定）
docker compose -p "$E2E_COMPOSE_PROJECT" -f docker-compose.yml -f docker-compose.e2e.yml -f docker-compose.record.yml up -d --build --wait

# 錄製全部 7 支場景（S1～S7，含本機 Mock OIDC 社群登入）並自動產生離線展示頁
npm run record:scenarios

# 僅重錄單一場景（例如 S2）
npm run record:scenarios -- 02-developer-admin-sso-consent

# 僅重建離線展示總覽頁（不重錄影片）
npm run record:index

# 清理隔離錄影環境
docker compose -p "$E2E_COMPOSE_PROJECT" -f docker-compose.yml -f docker-compose.e2e.yml -f docker-compose.record.yml down -v --rmi local
```

錄影完成後，可直接以瀏覽器開啟 `artifacts/scenario-videos/index.html`（零外部依賴，支援 `file://` 離線播放 6 支 `.webm` 並顯示「已錄製／尚未錄製」狀態）；`artifacts/scenario-videos/` 已列入 `.gitignore`，不納入版控。團隊亦可於 GitHub Actions 手動觸發 `.github/workflows/record-scenarios.yml`（`workflow_dispatch`）遠端產出並下載保留 14 天的 Artifact。

#### commit 前檢查與 CI

`npm run check` 檢查 e2e 型別、`scripts/*.sh`、`scripts/tickets/*.sh` 與 `.githooks/*` 語法，以及 `docs:build` 的產出物是否與來源同步（**不含互動圖** `docs/diagrams-interactive/`）。

啟用版控內的 git hook，每個 clone 執行一次即可（worktree 共用此設定）：`git config core.hooksPath .githooks`。啟用後每個 worktree 都要先 `npm ci`。hook 會擋下：

- `npm run check` 未通過（檢查的是即將提交的內容）
- commit 訊息含 Co-authored-by
- 工單分支（名稱以單號開頭）的訊息最後一行不是 `Bundle: #N`

GitHub Actions（`.github/workflows/ci.yml`）在 PR 與推送 `main` 時執行 `check`、`scripts/verify-checks.sh`（驗證 hook 與 `check`）、建置三個前端並跑後端完整測試，不含瀏覽器測試。

已知限制：

- cherry-pick、revert 不觸發 commit-msg；`--no-verify` 會略過 hook。
- 沒有衝突的 rebase 不重新檢查被搬移的 commit。
- `git merge` 自動產生的合併 commit 不跑 pre-commit，由 CI 補查。
- 工單分支上 `commit --amend` 合併 commit 時，訊息需自帶 `Bundle: #N`。

---

### 部署注意：Data Protection 金鑰環

identity-api（TOTP 密鑰、Session Cookie）、developer-api（API Secret）把敏感資料以 ASP.NET Core Data Protection 加密保存，金鑰環一旦遺失就無法解密。

- 非開發環境（`ASPNETCORE_ENVIRONMENT` 不是 `Development`）**必須**設定 `Auth__DataProtectionKeyDirectory`，否則 identity-api、developer-api 啟動即失敗。
- identity-api（含授權中心）、developer-api 共用同一個目錄（Application Name 固定為 `auth-platform`）。
- 目錄須掛載持久化磁碟並納入備份；金鑰預設 90 天自動輪替，舊金鑰保留用於解密，不可刪除。

## 規格文件與架構指南 (Documentation & Specs)

- 🌟 **平台導讀手冊與 10 大使用場景流程圖（Markdown 來源）**：
  - [`docs/auth-platform-guide.md`](docs/auth-platform-guide.md)（涵蓋系統拓撲、核心概念、10 大使用場景流程圖、ADR 總覽與常用指令）
- 🌐 **整合版文件中心（導讀指南 ＋ 5 套 OpenAPI UI 檢視器，支援 30 組亮暗雙主題）**：
  - [`docs/auth-platform-spec-guide.html`](docs/auth-platform-spec-guide.html)（由 `npm run docs:build` 依 `docs/auth-platform-guide.md` 與 `docs/specs/*.yaml` 自動產生；可用 `node scripts/build-docs.mjs --list-themes` / `--theme <名稱>` 指定預設 `/to-html` 配色，並支援 Scalar、Redoc、Stoplight Elements、RapiDoc、Swagger UI）
- 📖 **端到端驗收與啟動手冊**：
  - [`docs/oauth-e2e-verification.md`](docs/oauth-e2e-verification.md)
  - [`docs/specs/developer-portal-spec.md`](docs/specs/developer-portal-spec.md)
- 📐 **OpenAPI 3.0 契約定義**：
  - 全部服務統合版（自動合併）：[`docs/specs/auth-platform-all-v1.yaml`](docs/specs/auth-platform-all-v1.yaml)
  - 會員中心：[`docs/specs/identity-api-v1.yaml`](docs/specs/identity-api-v1.yaml)
  - 授權伺服器：[`docs/specs/auth-server-v1.yaml`](docs/specs/auth-server-v1.yaml)
  - 開發者後台：[`docs/specs/developer-api-v1.yaml`](docs/specs/developer-api-v1.yaml)
  - 管理後台：[`docs/specs/admin-api-v1.yaml`](docs/specs/admin-api-v1.yaml)
- 🏛️ **架構決策記錄 (Architecture Decision Records, ADR)**：
  - 位於 [`docs/adr/`](docs/adr/)，完整記錄 ADR 0001 至 ADR 0018 之技術選型與取捨權衡（含社群登入，見 ADR 0014）。
- 📚 **領域模型與統一語言**：
  - 詳見 [`GLOSSARY.md`](GLOSSARY.md)。

---

## 已擴充的 Phase 3 能力（#21、#22）

以下功能已完成架構設計與實作（見 [ADR 0008](docs/adr/0008-member-api-protection-and-native-app-auth.md)）：

- 📱 **手機號碼與簡訊 SMS OTP 驗證**（Issue [#21](https://github.com/yaochangyu/auth-platform/issues/21) 與 [`docs/specs/mobile-phone-sms-otp-spec.md`](docs/specs/mobile-phone-sms-otp-spec.md)）：
  - 資料庫擴充手機欄位與已驗證手機唯一索引。
  - 簡訊 OTP 驗證端點（實作採用 `sms_otps` 資料表，未採用規格原列的 `sms_outbox_messages`）。
  - 支援「Email 或 手機號碼」雙軌識別登入。
- 🛡️ **identity-api 雙軌鑑權、Native App 授權與欄位增量補填**（Issue [#22](https://github.com/yaochangyu/auth-platform/issues/22) 與 [`docs/specs/phase3-dual-scheme-and-native-app-spec.md`](docs/specs/phase3-dual-scheme-and-native-app-spec.md)）：
  - 為 Native App 與第三方提供 Bearer JWT 離線驗證通道。
  - 第一方客戶端資料增量補填（`PATCH /api/v1/member/profile`）與防弊欄位 Write-Once 保護。
  - 全鏈路權杖撤銷與安全戳記連動。

