# Auth Platform 統一身分與授權平台指南

> **一句話定位**：`auth-platform` 是遵循 **OAuth 2.1** 與 **OpenID Connect (OIDC)** 規範建構的多服務身分識別中心（IdP）與授權平台，同時服務 **自然人終端會員 (User-Facing)** 與 **伺服器對伺服器 (S2S / M2M)** 整合場景。

---

## 一、平台介紹與核心設計哲學

### 1.1 為什麼需要這個平台？

在多子系統、多合作夥伴與跨終端（Web SPA + 原生 App + 後端微服務）並存的架構中，若各系統各自維護帳密、Session 與金鑰，極易引發憑據外洩、越權存取（IDOR/BOLA）以及無法即時撤銷權限的風險。

`auth-platform` 將身分認證與授權邊界集中並強制分流：

| 維度 | 一般使用者通道 (User-Facing) | 伺服器端通道 (Server-Facing / M2M) |
|---|---|---|
| **互動對象** | 自然人會員（Web SPA、iOS/Android 原生 App） | 合作夥伴後端、內部微服務、排程任務 |
| **身分核心** | `MemberId`（特定自然人） | `ClientId` 或 `ApiKeyId`（機器 / 應用身分） |
| **認證與授權機制** | 主網域 Session Cookie ＋ OAuth 2.1 Authorization Code + PKCE (`S256`) | Client Credentials Grant 或 API Key + HMAC-SHA256 請求簽章 |
| **憑證壽命與特性** | Access Token 15 分鐘（RS256 JWT）；Refresh Token 30 天滑動輪替 | Access Token 15 分鐘（無 Refresh Token）；API Key 雙金鑰平滑輪替 |
| **存取權限控制** | Scopes（`openid`, `profile`, `email`, `offline_access`）＋ Consent 同意 | Service Scopes（`m2m:profile` 等）與開發者應用管理隔離 |
| **核心防禦機制** | 強制 302 重定向隔離憑據、Security Stamp 秒級失效、RTR 重放撤銷 | 固定時間比對防時序攻擊、±5 分鐘 Timestamp 防重放、緊急斷路器 |

### 1.2 關鍵技術指標速覽

- **技術棧**：.NET 10 (LTS) + ASP.NET Core + OpenIddict + EF Core + PostgreSQL 16 + Vue 3 (Composition API + Tailwind / shadcn-vue)。
- **OAuth 2.1 強制安全**：只允許 Authorization Code + PKCE（`code_challenge_method=S256`）與 Client Credentials；全面廢除 Implicit 與密碼模式（ROPC）。
- **憑證與權杖時效**（皆對齊程式實作預設值）：
  - Authorization Code：`1 分鐘`（單次使用）
  - Consent Ticket（`consent_id`）：`5 分鐘`（Data Protection 加密、單次消費）
  - Access Token：`15 分鐘`（RS256 非對稱簽章 JWT、不加密以利各服務透過 JWKS 離線驗證）
  - Refresh Token：`30 天`滑動效期（受會員 Session 30 天上限限制）、`ReuseLeeway = 0`（偵測到任何舊 Token 重用即觸發家族全撤銷）
  - 暴力破解防護：同一帳號＋IP 連續失敗第 4 次起須等待（最長 5 分鐘），累計 `100 次`停用密碼登入
  - 簡訊 SMS OTP：`60 秒`發送冷卻期、`5 分鐘`有效時間
  - HMAC S2S 請求時差容許：`±5 分鐘`（300 秒）、Body 上限 `1 MB`
- **錯誤回應格式**：所有業務 API 錯誤統一採用 **RFC 7807 Problem Details**（`application/problem+json`），OAuth 2.1 端點依規範回傳標準 JSON error 物件。

---

## 二、系統全景與 10 容器服務拓撲

本專案透過 `docker-compose.yml` 編排 **10 個容器** 與 **7 個持久化磁碟區**（`postgres-data`、`dp-keys`、`auth-keys`、`ldap-config`、`ldap-data`、`ldap-pki`、`ldap-client`）。

### 2.1 容器與服務清單

| 服務模組 | 容器名稱 | 本機存取網址 / 埠號 | 技術棧 | 職責與邊界 |
|---|---|---|---|---|
| **核心資料庫** | `postgres` | 內部網路 `5432` | PostgreSQL 16 Alpine | 單一共享實體資料庫，各微服務維護獨立 `DbContext` 與 Migration 歷程表；`audit_logs` 內建防篡改觸發器 |
| **員工目錄** | `openldap` | 內部網路 `636`（LDAPS，不對主機開 port） | OpenLDAP（tools/openldap） | 員工帳號的密碼存放處與密碼政策；`identity-api` 以 LDAPS 連接（登入、改密碼、重設密碼、員工帳號管理） |
| **虛擬郵件截獲** | `mailpit` | SMTP `1025` / Web UI `:8025` | Mailpit | 本機與 E2E 驗收環境取代真實 SMTP，攔截註冊驗證信與密碼重設信供檢視與自動化讀取 |
| **虛擬簡訊截獲** | `smspit` | HTTP `:8026` | Node.js (tools/smspit) | 模擬台灣三竹簡訊（Mitake SMS）閘道，攔截 6 碼 SMS OTP 供測試撈取 |
| **會員中心 API** | `identity-api` | 經 `member-web` Nginx 代理 | .NET 10 Web API | 自然人註冊、Email/SMS 驗證、登入退避、密碼重設、簽發 `.1111.com.tw` Cookie、雙軌鑑權個人檔案 |
| **會員中心前端** | `member-web` | `http://member.1111.com.tw:8080` | Vue 3 + Tailwind + Nginx | 會員登入／註冊／個人資料／已連結應用程式撤銷；同時將 `/api/v1/oauth/consent/*` 代理至 `identity-api` |
| **授權中心** | 併入 `identity-api`（ADR 0013） | `http://auth.1111.com.tw:8091` | OpenIddict + .NET 10 | OIDC Discovery、JWKS、`/connect/authorize`、Consent Ticket、`/connect/token`、UserInfo、Revocation |
| **開發者 API** | `developer-api` | 經 `developer-web` Nginx 代理 | .NET 10 Web API | 開發者應用專案 CRUD、OAuth Client 設定、雙 Secret 輪替、API Key 發行與 M2M HMAC 驗簽 |
| **開發者後台** | `developer-web` | `http://developer.1111.com.tw:8092` | Vue 3 + shadcn-vue + Nginx | 採 Dogfooding（透過授權中心 SSO 登入）管理自己擁有的應用專案與金鑰 |
| **管理員 API** | `admin-api` | 經 `admin-web` Nginx 代理 | .NET 10 Web API | 限定 `admin_api` scope 且 `role=admin` 或 `super_admin`（管理員人事異動僅限已啟用 2FA 的 `super_admin`）；全平台應用審核、一鍵緊急斷路器、不可篡改稽核日誌查詢 |
| **管理後台** | `admin-web` | `http://admin.1111.com.tw:8093` | Vue 3 + shadcn-vue + Nginx | 管理員審核與斷路作業操作介面 |

### 2.2 內建種子 OAuth Client（`ClientSeeder.cs`）

`identity-api` 啟動時會自動建立並同步以下種子客戶端（皆強制啟用 PKCE `S256`）：

| Client ID | 名稱 | 類型 | Consent 模式 | 授權 Scopes |
|---|---|---|---|---|
| `member-web-spa` | 會員中心 | Public | `Implicit`（免同意） | `openid`, `profile`, `email`, `offline_access` |
| `native-mobile-app` | 官方行動 App | Public | `Implicit`（免同意） | `openid`, `profile`, `email`, `offline_access` |
| `developer-web` | 開發者後台 | Public | `Implicit`（免同意） | `openid`, `profile`, `email`, `developer_api` |
| `admin-web` | 管理後台 | Public | `Implicit`（免同意） | `openid`, `profile`, `email`, `admin_api` |
| `demo-third-party-app` | 示範第三方應用程式 | Public | `Explicit`（需會員同意） | `openid`, `profile`, `email`, `offline_access` |
| `demo-confidential-app` | 示範後端應用程式（僅設 `Auth:DemoClientSecret` 時建立） | Confidential | `Implicit` | `openid`, `profile`, `email`, `offline_access` |

### 2.3 關鍵共享磁碟區

| 磁碟區 | 掛載服務 | 內容與重要性 |
|---|---|---|
| `dp-keys` | `identity-api`、`developer-api`（`/keys/dp`） | ASP.NET Core Data Protection 金鑰環（共用 Application Name `auth-platform`）。遺失將導致 SSO Cookie 無法跨站解密，且已加密的 API Secret 無法驗簽。 |
| `auth-keys` | `identity-api`（`/keys/auth`） | RSA 非對稱 JWT 簽章私鑰（`auth-signing-key.pem`）與加密金鑰。遺失將導致所有既有 Token 簽章驗證失效。 |
| `postgres-data` | `postgres` | 全平台持久化業務資料、OpenIddict 授權與不可篡改稽核日誌。 |
| `ldap-data` | `openldap` | 員工目錄資料。遺失將導致員工帳號無法登入，須與 PostgreSQL 同時間點備份。 |
| `ldap-config` | `openldap` | `cn=config`，每次啟動由映像重建。 |
| `ldap-pki` | `openldap` | 自建 CA 與伺服器私鑰。 |
| `ldap-client` | `openldap`；`identity-api`（唯讀） | CA 公開憑證與服務帳號密碼。 |

---

## 三、統一領域語言速查（Ubiquitous Language）

撰寫規格、開發 API 或檢視日誌時，全團隊遵守 `GLOSSARY.md` 統一術語：

| 標準術語 | 定義 | 應避免的混淆詞 |
|---|---|---|
| **Member / Pending Member** | 已註冊且經驗證 Email 的自然人；`#117` 以前遺留的未驗證帳號為 Pending Member（可重新申請註冊或透過忘記密碼改收註冊驗證信啟用） | User, Account, InactiveAccount |
| **Session Cookie** | 網域 `.1111.com.tw` 的 `HttpOnly`、`SameSite=Lax` 安全 Cookie（`.AspNetCore.Cookies`） | BearerToken, JWT |
| **Security Stamp** | 會員表上的動態戳記；修改或重設密碼時刷新，使所有舊 Cookie 與歷史授權權杖立即失效 | SessionId, TokenVersion |
| **Outbox Message** | 與業務寫入在同一資料庫交易產生的通知事件紀錄，由背景服務非同步可靠派發 Email / SMS | MailQueueItem, Job |
| **Consent Ticket** | 授權中心以 Data Protection 加密簽章的 5 分鐘單次性授權上下文憑證（`consent_id`） | ConsentToken, FlowId |
| **Connected App** | 經會員本人授權同意存取特定範疇的第三方應用；會員可於會員中心查看並主動撤銷 | ThirdPartyClient, Integration |
| **Application Ownership** | 將應用專案綁定建立者 `MemberId` 的資料隔離規則；開發者存取他人專案一律回 `404` | TenantBinding |
| **Circuit Breaker** | 管理員將應用設為 `Suspended` 時，單一交易鎖定並作廢其所有 API Key、授權紀錄與 Token | Kill Switch, Ban |
| **External Identity** | 會員在某個社群提供者（Google、Microsoft…）上的（提供者, `sub`）；身分以它為準，不以 Email 為準，解除綁定採軟刪除 | SocialAccount, OAuthLink |
| **Social Login** | 以社群帳號登入或註冊會員中心；仍須通過會員自己的 2FA，Email 未驗證或拿不到時走補填流程 | SSO, FederatedLogin |
| **Attribute Completion** | 增量更新未填寫之會員擴充欄位；防弊特徵欄位（如生日）採 **Write-Once** 寫入鎖定 | ProfileOverride |

---

## 四、使用場景與詳細流程圖（10 大核心情境）

---

### 場景 1：跨站基礎架構協作與安全邊界總覽

- **適用角色**：架構師、維運 / DevOps 工程師、新進開發者
- **前置條件**：`docker compose up -d` 全數容器進入 `healthy` 狀態，本機 `/etc/hosts` 已將四個 `.1111.com.tw` 子網域指向 `127.0.0.1`。
- **互動與設計解析**：
  1. 瀏覽器分別透過 `8080`（會員中心）、`8091`（授權中心）、`8092`（開發者後台）、`8093`（管理後台）進入各系統。
  2. 三個前端 SPA（`member-web`、`developer-web`、`admin-web`）皆由 Nginx 同源反向代理對應的後端 `/api/`，避免 CORS 複雜度並隔離後端容器埠號。
  3. `member-web` 特別針對 `/api/v1/oauth/consent/` 代理至 `identity-api:8080`，讓會員在熟悉的 `member.1111.com.tw` 網域呈現同意畫面，同時仍由授權中心掌控票證核驗與 302 導回。
  4. `identity-api`、`identity-api`（OAuth 端點）、`developer-api` 掛載同一個 `dp-keys` 目錄與 `SetApplicationName("auth-platform")`，確保主網域 Cookie 與加密金鑰跨服務互通。

<!-- diagram: 01-system-topology | 系統全景與 10 容器服務拓撲 -->
```mermaid
flowchart TB
  Browser["使用者瀏覽器 / 原生 App"]
  ExternalS2S["外部夥伴後端 (M2M)"]

  subgraph Edge["對外入口與 Nginx 反向代理"]
    MW["member-web :8080 (Vue 3)"]
    AS["identity-api (OAuth) :8091"]
    DW["developer-web :8092 (Vue 3)"]
    AW["admin-web :8093 (Vue 3)"]
  end

  subgraph Core["內部微服務邊界"]
    MA["identity-api (.NET 10)"]
    DA["developer-api (.NET 10)"]
    AA["admin-api (.NET 10)"]
  end

  subgraph Infra["共享資料與持久化磁碟區"]
    PG[("postgres :5432")]
    DP[("dp-keys 共享金鑰環")]
    AK[("auth-keys RSA 簽章金鑰")]
    MP["mailpit :8025 (SMTP 1025)"]
    SP["smspit :8026 (虛擬三竹閘道)"]
    LDAP[("openldap :636 (員工目錄)")]
  end

  Browser -->|".1111.com.tw Cookie"| MW
  Browser -->|"OAuth 2.1 302 / Token"| AS
  Browser -->|"Dogfooding Bearer JWT"| DW
  Browser -->|"Dogfooding Bearer JWT"| AW
  ExternalS2S -->|"Client Credentials"| AS
  ExternalS2S -->|"API Key + HMAC"| DW

  MW -->|"/api/v1/auth, /member"| MA
  MW -->|"/api/v1/oauth/consent"| AS
  DW -->|"/api/v1/applications, /m2m"| DA
  AW -->|"/api/v1/admin/*"| AA

  MA --> PG
  AS --> PG
  DA --> PG
  AA --> PG

  MA -.->|"讀寫 Cookie 金鑰"| DP
  AS -.->|"解密 SSO Cookie"| DP
  DA -.->|"加解密 API Secret"| DP
  AS -.->|"RS256 簽章 / JWKS"| AK

  MA -->|"Outbox SMTP"| MP
  MA -->|"LDAPS"| LDAP
  MA -->|"Mitake HTTP"| SP
```

---

### 場景 2：會員雙軌註冊與啟用（Email 驗證 ＋ 手機 SMS OTP）

- **適用角色**：新註冊自然人會員
- **前置條件**：未擁有會員帳號（或為 `#117` 以前遺留之 `Pending` 狀態）；開發環境可透過 Mailpit (`:8025`) 與 SMSpit (`:8026`) 截獲通知。
- **互動步驟拆解**：
  1. **申請註冊與 Transactional Outbox**：會員提交 `POST /api/v1/auth/register`（僅送 `email`），`identity-api` 在交易內產生一次性註冊驗證權杖並寫入 `outbox_messages`（防探測設計：不論是否已註冊皆回 `200` 固定訊息與 500ms 最短耗時，已有帳號者改寄通知信）。
  2. **非同步可靠發信**：背景 `EmailDispatchWorker` 讀取 `outbox_messages`，透過 SMTP 將 `/register/complete?token=...` 連結寄至 Mailpit（正式環境寄至真實 SMTP）。
  3. **設定密碼並啟用帳號**：會員點擊連結，前端送出 `POST /api/v1/auth/register/complete` 設定密碼、暱稱與選填手機號碼，直接建立 `Active` 會員（存量 `Pending` 則更新為 `Active`）。
  4. **手機 SMS OTP 綁定與驗證**：會員請求 `POST /api/v1/auth/send-sms-otp`（`identity-api` 檢查同門號與用途 `60 秒`冷卻期，否則回 `429 Too Many Requests`），寫入 5 分鐘有效 OTP 並呼叫三竹簡訊／SMSpit；收到 6 碼後呼叫 `POST /api/v1/auth/verify-phone` 完成手機驗證（`phone_verified = true`）。
- **對應 API 端點**：
  - `POST /api/v1/auth/register`、`POST /api/v1/auth/register/complete`
  - `POST /api/v1/auth/send-sms-otp`、`POST /api/v1/auth/verify-phone`

<!-- diagram: 02-member-registration-otp | 會員雙軌註冊與啟用（Email Outbox ＋ SMS OTP） -->
```mermaid
sequenceDiagram
  autonumber
  actor U as 自然人會員
  participant W as member-web (8080)
  participant M as identity-api
  participant DB as PostgreSQL (Outbox)
  participant Mail as Mailpit / SMTP
  participant SMS as SMSpit / 三竹簡訊

  U->>W: 填寫 Email 送出申請註冊
  W->>M: POST /api/v1/auth/register
  M->>DB: 交易寫入 RegistrationToken + OutboxMessage
  DB-->>M: Commit 成功
  M-->>W: 200 OK (固定訊息，不洩漏帳號狀態)

  loop 背景 EmailDispatchWorker 輪詢
    M->>DB: 撈取待處理 OutboxMessage
    M->>Mail: SMTP 寄送含驗證 Token 的註冊連結
    M->>DB: 標記 OutboxMessage 已完成
  end

  U->>W: 點擊信中連結並設定密碼、暱稱
  W->>M: POST /api/v1/auth/register/complete
  M->>DB: 核銷 Token，建立 Active 會員
  M-->>W: 201 Created (會員狀態 Active)

  opt 綁定並驗證手機號碼
    U->>W: 輸入手機門號請求簡訊 OTP
    W->>M: POST /api/v1/auth/send-sms-otp
    M->>DB: 檢查 60 秒冷卻期，寫入 5 分鐘 OTP
    M->>SMS: 呼叫 Mitake HTTP API 發送 6 碼驗證碼
    M-->>W: 200 OK (cooldown 60s)
    U->>W: 輸入 6 碼驗證碼
    W->>M: POST /api/v1/auth/verify-phone
    M->>DB: 比對 OTP 並標記手機已驗證
    M-->>W: 200 OK
  end
```

---

### 場景 3：雙軌登入、暴力破解退避與密碼重設（Security Stamp 秒級撤銷）

- **適用角色**：已啟用會員（多裝置瀏覽器使用者）
- **前置條件**：會員狀態為 `Active`；已設定 Email 或已驗證手機號碼。
- **互動步驟拆解**：
  1. **雙軌登入**：會員可在 `POST /api/v1/auth/login` 傳入 Email（含 `@`）或手機號碼。
  2. **暴力破解防禦（退避與停用）**：同一帳號＋IP 第 4 次起失敗須等待 5 秒、30 秒、5 分鐘（等待中回 `429`，附 `retryAfterSeconds`）；跨 IP 累計 `100 次`停用密碼登入（`403`），以忘記密碼重設後恢復。
  3. **簽發主網域 SSO Cookie**：驗證成功後清除失敗計數，寫入包含 `MemberId` 與當前 `SecurityStamp` 的 `.AspNetCore.Cookies`（`Domain=.1111.com.tw`、`HttpOnly`、`SameSite=Lax`）。若帶合法同主網域 `returnUrl`（如授權中心跳轉過來的請求），則回傳供前端跳轉。
  4. **忘記／重設／變更密碼與跨裝置註銷**：會員呼叫 `POST /api/v1/auth/forgot-password` → `reset-password`（或已登入呼叫 `PUT /api/v1/member/password`）時，系統立即重新產生資料庫中的 `SecurityStamp`（ADR 0002）。
  5. **Fail-Closed 即時踢出**：其他裝置拿著舊 Cookie 或歷史 Refresh Token 發出請求時，`OnValidatePrincipal` 與 `TokenController` 直接查資料庫比對 `SecurityStamp`（刻意不加 TTL 快取，消除時間窗），一旦不符立即拒絕並登出。
  6. **密碼政策與稽核（#113）**：新密碼不可與目前及前 3 次相同；超過 180 天未變更時，登入回 `403 password-expired`，改密碼後直接登入（到期前 14 天起提示）。到期期間不發新的 OAuth 授權，社群登入不受影響。登入失敗與密碼異動永久寫入管理稽核紀錄（ADR 0016）。
- **對應 API 端點**：
  - `POST /api/v1/auth/login`、`POST /api/v1/auth/logout`
  - `POST /api/v1/auth/forgot-password`、`POST /api/v1/auth/reset-password`、`PUT /api/v1/member/password`
  - `POST /api/v1/auth/expired-password`、`GET /api/v1/member/password/status`

<!-- diagram: 03-login-lockout-security-stamp | 雙軌登入、暴力破解退避與 Security Stamp 秒級註銷 -->
```mermaid
sequenceDiagram
  autonumber
  actor U as 會員 (裝置 A / 裝置 B)
  participant M as identity-api
  participant DB as PostgreSQL (members)
  participant AS as identity-api OAuth

  Note over U,M: 1. 裝置 A 雙軌登入與暴力破解退避
  U->>M: POST /api/v1/auth/login (Email 或手機 + 密碼)
  M->>DB: 查詢會員、帳號累計與退避狀態
  alt 退避等待中
    M-->>U: 429 Too Many Requests (retryAfterSeconds)
  else 密碼驗證通過 (Status = Active)
    M->>DB: 重設失敗計數為 0
    M-->>U: 200 OK + Set-Cookie (.AspNetCore.Cookies, 含 SecurityStamp v1)
  end

  Note over U,AS: 2. 裝置 B 也登入取得舊 Cookie (Stamp v1)
  U->>M: 裝置 B 登入成功 (持有 Stamp v1 Cookie)

  Note over U,AS: 3. 裝置 A 執行重設或變更密碼
  U->>M: PUT /api/v1/member/password (或 reset-password)
  M->>DB: 更新 PasswordHash 並刷新 SecurityStamp = v2
  M-->>U: 200 OK (僅裝置 A 重簽 Stamp v2 Cookie)

  Note over U,AS: 4. 裝置 B 繼續存取即刻被踢出
  U->>M: 裝置 B 帶 Stamp v1 Cookie 請求保護端點
  M->>DB: OnValidatePrincipal 即時比對 SecurityStamp (v1 != v2)
  M-->>U: 401 Unauthorized + 清除 Cookie
  U->>AS: 裝置 B 嘗試用舊授權換票
  AS->>DB: TokenController 比對 SecurityStamp (v1 != v2)
  AS-->>U: 400 invalid_grant (要求重新授權)
```

---

### 場景 4：Silent SSO ＋ OAuth 2.1 PKCE ＋ 5 分鐘加密 Consent Ticket

- **適用角色**：第一方 SPA（`developer-web`、`admin-web`、`member-web`）、第三方應用程式（`demo-third-party-app`）、終端會員
- **前置條件**：客戶端於前端產生隨機 `code_verifier` 並計算 `code_challenge = Base64URL(SHA256(code_verifier))`。
- **互動步驟拆解**：
  1. **發起授權（302 重定向隔離）**：客戶端導向 `GET /connect/authorize?client_id=...&response_type=code&code_challenge=...&code_challenge_method=S256`。
  2. **SSO 檢查**：`identity-api`（OAuth 端點） 用共享 `dp-keys` 解密 `.AspNetCore.Cookies` 並驗證 `SecurityStamp`。
     - 若未登入：若 `prompt=none` 回傳 `error=login_required`；否則 302 導向 `member.1111.com.tw/login?returnUrl=...`，登入完自動回跳 `/connect/authorize`。
  3. **Consent 分流**：
     - **第一方應用（`ConsentType=Implicit`）**：無感跳過同意頁，直接建立 Ad-hoc 授權紀錄並核發 1 分鐘有效 `code`，302 導回 `redirect_uri`。
     - **第三方應用（`ConsentType=Explicit`）**：若尚無涵蓋本次 Scopes 與生效中必要欄位／使用目的之 Permanent 授權，將請求上下文與當下核准欄位設定快照以 Brotli 壓縮後經 Data Protection 加密簽章成 **5 分鐘單次有效 `consent_id`**，302 導向 `member-web` 的 `/oauth/consent?consent_id=...`。
  4. **逐欄知情同意與最小揭露**：`member-web` 透過同源代理呼叫 `GET /api/v1/oauth/consent/{consentId}` 顯示即時查詢的應用名稱、票證快照內的逐欄申請清單（必要/選填、開發者填寫之使用目的、會員尚未填寫或手機未驗證之「尚未填寫」標記）；會員可取消勾選選填欄位（必要欄位不可取消），並以瀏覽器原生表單 `POST /api/v1/oauth/consent/{consentId}` 提交（`application/x-www-form-urlencoded`），僅依票證快照寫入 Permanent 授權與已同意欄位後 302 回 `/connect/authorize`（若同意期間發生需重問的變更則再次詢問，否則完成發碼）。若應用上線後核准新增必要欄位而會員點擊拒絕，僅本次導回 `access_denied`，原有效授權不受影響。
  5. **PKCE 換票與統一欄位過濾**：客戶端帶 `code` + `code_verifier`（Confidential Client 另附 `client_secret`）呼叫 `POST /connect/token`，取得 15 分鐘 Access Token、ID Token 與 Refresh Token；第三方於 ID Token（`email`、`email_verified`，含換票與續約）、`/connect/userinfo` 與 `GET /api/v1/member/profile` 共用同一套欄位授權過濾規則，僅回傳「應用生效核准且會員已同意未收回」的欄位（UserInfo/Profile 未填寫回傳 `null` 且不回傳內部狀態欄位；ID Token 未填寫時省略 `email` 並設 `email_verified=false`）。
- **對應 API 端點**：
  - `GET /connect/authorize`、`GET /api/v1/oauth/consent/{consentId}`、`POST /api/v1/oauth/consent/{consentId}`
  - `POST /connect/token`、`GET|POST /connect/userinfo`、`GET /api/v1/member/profile`、`GET /.well-known/jwks.json`

<!-- diagram: 04-silent-sso-oauth-pkce-consent | Silent SSO、OAuth 2.1 PKCE 與 5 分鐘 Consent Ticket -->
```mermaid
sequenceDiagram
  autonumber
  actor U as 會員瀏覽器
  participant App as 第三方 / 第一方 App
  participant AS as identity-api OAuth (8091)
  participant MW as member-web (8080)

  App->>App: 產生 code_verifier 與 code_challenge (S256)
  U->>AS: GET /connect/authorize (client_id, code_challenge, state, scope)
  AS->>AS: 用共享 dp-keys 解密 .AspNetCore.Cookies + 檢查 SecurityStamp

  alt 尚未登入
    AS-->>U: 302 導向 member.1111.com.tw/login?returnUrl=...
    U->>MW: 完成登入 (取得 SSO Cookie) 後自動回跳 /connect/authorize
  end

  alt 第三方 Client 且無既有涵蓋授權或欄位待重同意 (Explicit)
    AS->>AS: 簽發 5 分鐘單次加密 consent_id
    AS-->>U: 302 導向 /oauth/consent?consent_id=...
    U->>MW: GET /api/v1/oauth/consent/{consentId} (經 Nginx 代理至 AS)
    MW-->>U: 顯示應用名稱、逐欄目的、必要/選填與尚未填寫標記
    U->>AS: 原生表單 POST /api/v1/oauth/consent/{consentId} (decision=approve, fields[])
    AS->>AS: 消耗票證、驗證必要欄位未取消、寫入 Permanent 授權與欄位紀錄
    AS-->>U: 302 回 /connect/authorize
  end

  AS-->>U: 302 redirect_uri?code=AUTH_CODE&state=... (1 分鐘效期)
  U->>App: 帶回 code 與 state
  App->>AS: POST /connect/token (grant_type=authorization_code, code, code_verifier)
  AS->>AS: 驗證 PKCE S256 與 SecurityStamp
  AS-->>App: 200 OK (access_token 15m RS256, id_token, refresh_token 30d)
  App->>AS: GET /connect/userinfo (Authorization: Bearer access_token)
  AS-->>App: 200 OK (僅回傳生效核准且已同意之欄位, Cache-Control: no-store)
```

---

### 場景 5：Refresh Token 輪替（RTR）、重放偵測與主動撤銷

- **適用角色**：具備 `offline_access` 權限之第一方／第三方應用程式
- **前置條件**：客戶端持有有效的 `refresh_token`（30 天滑動效期），且授權當下的會員 Session 仍有效（未登出、閒置未滿 14 天、建立未滿 30 天；因此最長到登入後 30 天）。
- **互動步驟拆解**：
  1. **正常輪替（RTR）**：Access Token 15 分鐘到期後，客戶端呼叫 `POST /connect/token`（`grant_type=refresh_token`）。`identity-api`（OAuth 端點） 核對會員最新 `SecurityStamp` 與最新 `role`，簽發全新 Access Token 與**全新 Refresh Token `RT2`**，同時使舊 `RT1` 立即失效。
  2. **重放攻擊偵測（Family Revocation）**：因 `ReuseLeeway = 0`（零寬限），一旦任何一方（攻擊者或已外洩的舊客戶端）嘗試重用已作廢的 `RT1`，OpenIddict 立即偵測重放，將同一個 `AuthorizationId` 底下的整個授權家族（包含尚未使用的 `RT2`）全部作廢，並回傳 `400 invalid_grant`。
  3. **主動撤銷（RFC 7009）**：會員登出或解除連動時，客戶端呼叫 `POST /connect/revocation` 主動廢止 Refresh Token；會員亦可於會員中心「已連結應用程式」呼叫 `DELETE /api/v1/member/connected-apps/{appId}` 從後端撤銷整個授權家族。
- **對應 API 端點**：
  - `POST /connect/token`（`grant_type=refresh_token`）
  - `POST /connect/revocation`
  - `GET /api/v1/member/connected-apps`、`DELETE /api/v1/member/connected-apps/{appId}`

<!-- diagram: 05-rtr-family-revocation | Refresh Token 輪替 (RTR)、重放偵測與主動撤銷 -->
```mermaid
sequenceDiagram
  autonumber
  participant App as 合法客戶端
  participant Attacker as 竊取 RT1 的攻擊者
  participant AS as identity-api OAuth
  participant DB as PostgreSQL (OpenIddict)

  Note over App,AS: 1. 合法換票：RT1 輪替為 RT2
  App->>AS: POST /connect/token (refresh_token=RT1)
  AS->>DB: 驗證 RT1 有效 + 檢查會員 SecurityStamp
  AS->>DB: 作廢 RT1，於同一 AuthorizationId 下簽發 RT2
  AS-->>App: 200 OK (新 Access Token + 新 Refresh Token RT2)

  Note over Attacker,AS: 2. 攻擊者重放已失效的 RT1 (ReuseLeeway = 0)
  Attacker->>AS: POST /connect/token (refresh_token=RT1)
  AS->>DB: 偵測到 RT1 已被 Redeemed
  AS->>DB: 觸發 Family Revocation：撤銷該 AuthorizationId 下所有 Token (含 RT2)
  AS-->>Attacker: 400 Bad Request (invalid_grant)

  Note over App,AS: 3. 合法客戶端後續用 RT2 也被迫中止，強制重新授權
  App->>AS: POST /connect/token (refresh_token=RT2)
  AS-->>App: 400 Bad Request (invalid_grant)

  Note over App,AS: 4. 正常登出主動撤銷 (RFC 7009)
  App->>AS: POST /connect/revocation (token=RT_active)
  AS->>DB: 標記授權與 Token 撤銷
  AS-->>App: 200 OK
```

---

### 場景 6：Native App 授權、identity-api 雙軌鑑權與屬性增量補填

- **適用角色**：官方原生行動 App（`native-mobile-app` Public Client）、第一方活動平台、第三方委託讀取服務
- **前置條件**：會員透過系統瀏覽器（ASWebAuthenticationSession / Custom Tabs）完成 `PKCE S256` 授權並取得 RS256 Bearer Access Token。
- **互動步驟拆解**：
  1. **雙軌鑑權分流（`DualScheme`）**：`identity-api` 自動檢查 `Authorization: Bearer <JWT>` 標頭：有則走 JWT Bearer 透過 `identity-api`（OAuth 端點） 的 JWKS 驗簽；無則走 `.AspNetCore.Cookies` 驗證瀏覽器 Session。
  2. **三級策略授權邊界**：
     - `ProfileAccess`（`GET /api/v1/member/profile`）：第一方 Cookie 或具 `profile` scope 的 Bearer Token 皆可讀取；第三方 Client Token 與 `/connect/userinfo` 共用逐欄授權過濾規則（僅回傳已核准且會員同意未收回的欄位，不回傳內部狀態欄位）。
     - `ProfileWriteAccess`（`PATCH /api/v1/member/profile`）：第一方 Cookie 或第一方 Client 具 `profile` scope 的 Bearer Token 可增量補填（支援僅傳部分欄位，未傳欄位保持不動）；第三方 Client Token 一律回 `403 Forbidden`。
     - `FirstPartyOnly`（`PUT /api/v1/member/password`、`GET/DELETE /api/v1/member/connected-apps`、`DELETE /api/v1/member/connected-apps/{appId}/fields/{field}`）：高敏感帳號治理與授權欄位收回操作**嚴格限定第一方 Cookie 會話**，任何 Bearer Token 呼叫一律回 `403 Forbidden`。
  3. **欄位可變性策略（Write-Once 防弊）**：如 `displayName`、聯絡資料等常態欄位可重複更新；防弊特徵欄位 **`birthday`（生日）採 Write-Once 原則**——首次未填時可補寫，一旦已有值後再次試圖修改，後端回傳 `409 Conflict`（`attribute-conflict`）。
- **對應 API 端點**：
  - `GET /api/v1/member/profile`、`PATCH /api/v1/member/profile`
  - `PUT /api/v1/member/password`、`GET /api/v1/member/connected-apps`、`DELETE /api/v1/member/connected-apps/{appId}`、`DELETE /api/v1/member/connected-apps/{appId}/fields/{field}`

<!-- diagram: 06-native-app-dual-scheme | Native App 雙軌鑑權與 Write-Once 屬性補填 -->
```mermaid
sequenceDiagram
  autonumber
  participant Mobile as 原生 App / 活動站 (Bearer JWT)
  participant Web as 會員中心 Web (Session Cookie)
  participant MA as identity-api (DualScheme)
  participant DB as PostgreSQL

  Note over Mobile,MA: 1. Native App 透過 PKCE 取得 Access Token (scope: openid profile)
  Mobile->>MA: GET /api/v1/member/profile (Authorization: Bearer JWT)
  MA->>MA: DualScheme 分流 -> JWT 驗簽 (JWKS) -> ProfileAccess 通過
  MA->>DB: 讀取會員個人檔案
  MA-->>Mobile: 200 OK (含 displayName, birthday 等欄位)

  Note over Mobile,MA: 2. 活動引導增量補填 (Write-Once 保護)
  Mobile->>MA: PATCH /api/v1/member/profile { "birthday": "1995-05-01" }
  MA->>DB: 檢查 birthday 目前為空 -> 寫入成功
  MA-->>Mobile: 200 OK
  Mobile->>MA: PATCH /api/v1/member/profile { "birthday": "1996-01-01" }
  MA->>DB: 偵測 birthday 已有值 (Write-Once 鎖定)
  MA-->>Mobile: 409 Conflict (生日屬性已存在且受 Write-Once 保護)

  Note over Mobile,MA: 3. 高敏感帳號治理操作隔離 (FirstPartyOnly)
  Mobile->>MA: PUT /api/v1/member/password (Bearer JWT)
  MA->>MA: FirstPartyOnly 檢查非 Cookie 會話
  MA-->>Mobile: 403 Forbidden

  Web->>MA: DELETE /api/v1/member/connected-apps/{appId} (Session Cookie)
  MA->>DB: 撤銷該第三方應用所有授權與 Refresh Token
  MA-->>Web: 200 OK
```

---

### 場景 7：開發者後台應用管理與 OAuth 雙金鑰平滑輪替

- **適用角色**：內部開發團隊或外部夥伴開發者
- **前置條件**：開發者已註冊並具備有效會員帳號。
- **互動步驟拆解**：
  1. **Dogfooding 無感登入**：開啟 `developer.1111.com.tw:8092`，`developer-web` 以自己向 `identity-api`（OAuth 端點） 申請的 `client_id=developer-web` 發起 PKCE 流程；因已有 `.1111.com.tw` Session Cookie 且為 Implicit 第一方，無需重新輸入密碼即取得帶 `developer_api` 範疇的 Access Token。
  2. **Application Ownership 隔離**：開發者建立應用專案（`POST /api/v1/applications`），系統自動綁定 `OwnerMemberId = sub` 並產生唯一 `clientId`（初始狀態為 `PendingReview`）。任何查詢或修改他人的專案一律回 `404 Not Found`（不洩漏資源存在）。
  3. **OAuth Client 設定與雙金鑰無縫輪替**：透過 `PUT /api/v1/applications/{id}/oauth-client` 設定 Confidential / Public、Redirect URIs 與允許 Scopes。發行 Client Secret（`POST .../secrets`）時，明文僅於建立當下顯示一次（資料庫僅存 SHA-256 雜湊）。`MultiSecretApplicationManager` 支援**最多 2 組同時有效 Secret**：先產新金鑰 → 部署更新後端 → 再呼叫 `DELETE .../secrets/{oldId}` 撤銷舊金鑰，達成零停機輪替。
  4. **會員資料欄位申請與上線後變更**：開發者透過 `PUT /api/v1/applications/{applicationId}/field-consents` 逐欄設定申請欄位、必要/選填與使用目的。上線後縮減（移除欄位、必要改選填）立即生效；擴張／改目的（新增欄位、選填改必要或變更目的）則進入待審；同時縮減與擴張的混合變更時，縮減部分立即套用至生效中設定，擴張部分留待審核。
  5. **M2M API Key 發行**：呼叫 `POST /api/v1/applications/{id}/api-keys` 發行帶環境前綴的 `apiKey`（`ak_live_...` / `ak_test_...`，存單向雜湊）與用於簽章的 `apiSecret`（`as_...`，Data Protection 加密保存），兩者明文皆僅於發行當下回傳一次。
- **對應 API 端點**：
  - `GET|POST /api/v1/applications`、`GET|PUT /api/v1/applications/{applicationId}`、`PUT /api/v1/applications/{applicationId}/field-consents`
  - `GET|PUT /api/v1/applications/{applicationId}/oauth-client`、`POST .../secrets`、`DELETE .../secrets/{secretId}`
  - `GET|POST /api/v1/applications/{applicationId}/api-keys`、`DELETE .../api-keys/{keyId}`

<!-- diagram: 07-developer-portal-dual-secret | 開發者後台 Dogfooding、雙 Secret 輪替與 API Key 發行 -->
```mermaid
sequenceDiagram
  autonumber
  actor Dev as 開發者
  participant DW as developer-web (8092)
  participant AS as identity-api OAuth (8091)
  participant DA as developer-api
  participant DB as PostgreSQL

  Note over Dev,AS: 1. Dogfooding 登入 (scope: developer_api)
  Dev->>DW: 開啟開發者後台
  DW->>AS: PKCE 授權 (client_id=developer-web, scope=openid profile email developer_api)
  AS-->>DW: 換取含 developer_api 範疇之 Access Token (僅存記憶體)

  Note over Dev,DB: 2. 建立應用專案 (Application Ownership 綁定 sub)
  Dev->>DA: POST /api/v1/applications (Bearer Token)
  DA->>DB: 寫入 Application (OwnerMemberId=sub, Status=PendingReview)
  DA-->>Dev: 201 Created (取得 applicationId 與 clientId)

  Note over Dev,DB: 3. OAuth 雙金鑰平滑輪替 (最多 2 組並存)
  Dev->>DA: PUT /api/v1/applications/{id}/oauth-client (Confidential + RedirectUris)
  Dev->>DA: POST /api/v1/applications/{id}/oauth-client/secrets (發行 Secret #1)
  DA-->>Dev: 201 Created (明文 cs_... 僅顯示一次)
  Dev->>DA: POST /api/v1/applications/{id}/oauth-client/secrets (發行 Secret #2)
  DA-->>Dev: 201 Created (兩組 Secret 同時有效，零停機切換)
  Dev->>DA: DELETE /api/v1/applications/{id}/oauth-client/secrets/{secret1Id}
  DA-->>Dev: 204 No Content (舊金鑰立即作廢)

  Note over Dev,DB: 4. 發行 S2S API Key
  Dev->>DA: POST /api/v1/applications/{id}/api-keys (environment=live, scopes)
  DA->>DB: 存 apiKey 雜湊 + DataProtection 加密 apiSecret
  DA-->>Dev: 201 Created (明文 ak_live_... 與 as_... 僅顯示一次)
```

---

### 場景 8：無固定 IP 伺服器對伺服器（S2S / M2M）雙模式驗證

- **適用角色**：合作夥伴後端服務、雲端無固定 IP Serverless / Container 服務
- **前置條件**：開發者後台已建立應用並取得 Confidential Client Secret 或 API Key + API Secret（且應用未被管理員緊急斷路）。
- **模式比較與步驟拆解**：
  - **模式 A：OAuth 2.1 Client Credentials Grant**
    1. 夥伴後端以 `client_id` + `client_secret`（HTTP Basic 或表單）呼叫 `POST /connect/token`（`grant_type=client_credentials`）。
    2. `identity-api`（OAuth 端點） 禁止申請 `openid` / `offline_access`，簽發 `sub = client_id` 的 15 分鐘 Access Token（無 Refresh Token）供呼叫資源服務。
  - **模式 B：API Key + HMAC-SHA256 請求簽章（免換票、防竄改與防重放）**
    1. 呼叫方組合規範化字串：`METHOD \n PATH_AND_QUERY \n TIMESTAMP \n SHA256_HEX(BODY)`。
    2. 以發行時取得的 `apiSecret`（`as_...`）對該字串計算小寫十六進位 **HMAC-SHA256** 簽章。
    3. 帶入三個標頭呼叫 `POST /api/v1/m2m/echo`（或其他受 HMAC 保護的服務端點）：`X-Api-Key`、`X-Timestamp`（Unix 秒）、`X-Signature`。
    4. `HmacAuthenticationHandler` 驗證：① 時差在 **±5 分鐘**內防重放；② Body ≤ 1 MB；③ 由雜湊找出有效且未過期/未作廢之金鑰並解密 `apiSecret`；④ 以 `CryptographicOperations.FixedTimeEquals` 固定時間比對簽章防範時序攻擊（失敗統一回 `401` 不洩漏細節）。
- **對應 API 端點**：
  - `POST /connect/token`（`grant_type=client_credentials`）
  - `POST /api/v1/m2m/echo`

<!-- diagram: 08-s2s-m2m-hmac | 無固定 IP S2S / M2M 雙模式驗證 -->
```mermaid
sequenceDiagram
  autonumber
  participant Svc as 夥伴後端 / 排程服務
  participant AS as identity-api OAuth
  participant DA as developer-api (HMAC Middleware)

  rect rgba(120, 140, 93, 0.08)
    Note over Svc,AS: 模式 A：OAuth 2.1 Client Credentials Grant
    Svc->>AS: POST /connect/token (Basic client_id:client_secret, grant_type=client_credentials)
    AS->>AS: 拒絕 openid / offline_access；驗證 Client 未被停用
    AS-->>Svc: 200 OK (Access Token 15m, sub=client_id)
  end

  rect rgba(217, 119, 87, 0.08)
    Note over Svc,DA: 模式 B：無固定 IP API Key + HMAC-SHA256 簽章
    Svc->>Svc: 組合 Canonical = "POST\n/api/v1/m2m/echo\n" + ts + "\n" + sha256(body)
    Svc->>Svc: sig = HMAC_SHA256(apiSecret, Canonical)
    Svc->>DA: POST /api/v1/m2m/echo (Headers: X-Api-Key, X-Timestamp, X-Signature)
    DA->>DA: 檢查 |now - X-Timestamp| <= 300s (防重放)
    DA->>DA: 查 API Key 狀態 (未過期/未撤銷/App 未斷路) 並解密 Secret
    DA->>DA: FixedTimeEquals 比對簽章 (防時序攻擊)
    alt 驗證通過且具所需 M2M Scope
      DA-->>Svc: 200 OK { clientId, apiKeyId, scopes, bodyLength }
    else 逾時、簽章不符或已斷路
      DA-->>Svc: 401 Unauthorized (不洩漏失敗細項)
    end
  end
```

---

### 場景 9：管理員審核、一鍵緊急斷路器與不可篡改稽核日誌

- **適用角色**：平台管理員（資料庫 `members.role = 'admin'` 或 `'super_admin'`）
- **前置條件**：第一位超級管理員於首次啟動以啟動權杖在 `admin-web` 初始設定頁建立（`POST /api/v1/setup/admin`，寫入稽核 `admin.bootstrap`，須先啟用二階段驗證才能使用管理功能），之後由超級管理員在「管理員管理」指派／撤銷其他管理員；管理員透過 `admin-web` 登入取得含 `admin_api` scope 的 Token（`identity-api`（OAuth 端點） 於換票當下讀取最新 `role` claim，因此若管理員被降級，下次換票立即失去權限）。
- **狀態轉換與斷路拆解**：
  1. **應用四狀態審核工作流**：新應用專案起始為 `PendingReview`（並寫入 OAuth Client 屬性 `pending_approval = true`，開發者編輯與重送全面鎖定回 `409`）；管理員可選擇：
     - **核准（`Active`）**：擁有者須為 `Active`（否則 `409 owner-suspended`）；清除 `pending_approval` 與 `suspended`，記錄 `application.approve` 稽核日誌並寄發核准通知信（**僅 `Active` 狀態可發行 Client Secret 與 API Key**）；
     - **退件（`Rejected`）**：必須填寫退件原因（`Reason`），維持 `pending_approval = true`，記錄 `application.reject` 稽核日誌並寄發退件通知信；開發者可於 `Rejected` 狀態修改應用／OAuth 設定後呼叫 `POST /api/v1/applications/{id}/resubmit` 清空前次 `ReviewComment` 回到 `PendingReview`；
     - **過時審核版本識別防護（`reviewVersion`）**：詳情端點回傳待審內容的 SHA-256 審核版本識別 `reviewVersion`。`PendingReview` 核准／退件與欄位變更審核皆須帶回 `reviewVersion`（未帶回 `400`），取消停用可省略（有帶仍會比對），緊急停用則忽略版本；後端在取得應用列 `FOR UPDATE` 後重新計算目前版本，不符時回 `409`（`https://auth.1111.com.tw/errors/stale-review-version`），不變更狀態、不寫稽核、不寄通知。管理後台遇 `stale-review-version` 或 `conflict` 重新載入後若仍可審核（或可取消停用），會停用審核與取消停用按鈕，須點選提示區內的「我已確認最新內容」才恢復（緊急停用不受此限）。已知限制：Logo 僅比對網址字串，相同網址下替換圖片內容不會偵測到變更；部署時須先上線 `admin-web` 再上線 `admin-api`（回復時順序相反），避免舊版前端未帶 `reviewVersion` 遭新版後端以 `400` 擋下；
     - **停用／斷路（`Suspended`）**：僅可從 `Active` 切換為 `Suspended`（必填 `Reason`），切換時觸發緊急斷路器（`application.suspend`）；從 `Suspended` 恢復為 `Active`（擁有者同樣須 `Active`，否則 `409 owner-suspended`）時寫入 `application.activate`。注意：**待審核的應用專案不可直接停用（回 `409`，不核准請改用退件），管理員亦無法將應用專案改回 `PendingReview`（`400`）或從 `Rejected` 直接切換為其他狀態（`409`）**。
  2. **一鍵緊急斷路器（Circuit Breaker）**：當呼叫 `PUT /api/v1/admin/applications/{id}/status` 設為 `Suspended` 時，`ApplicationStatusService` 在**單一資料庫交易**內先鎖擁有者會員列（`FOR SHARE`）、再以 `SELECT ... FOR UPDATE` 鎖定應用列並整批執行：
     - 標記 OpenIddict Client 屬性 `suspended = true`（拒絕所有新授權、新換票與 `client_credentials`）；
     - 撤銷該應用底下的**所有有效 API Key**；
     - 撤銷所有**既有授權紀錄（Authorizations）與所有已發行 Token（Tokens）**；
     - 回傳實際作廢數量（`revokedApiKeys`、`revokedAuthorizations`、`revokedTokens`）。
  3. **不可逆安全設計**：之後若取消停用恢復 `Active`，僅解除 Client 停用標記，**已作廢的歷史 API Key、授權與 Token 均不會復原**，必須重新申請與授權。
  4. **不可篡改 Audit Log**：每次核准／退件／停用／恢復成功後，同步寫入 `audit_logs`（含操作人 `actorMemberId`、動作、前後狀態、原因、作廢統計與受信任 Proxy 解析出的真實 IP）。PostgreSQL 觸發器在資料庫層直接阻擋任何 `UPDATE`、`DELETE` 與 `TRUNCATE` 操作，確保稽核軌跡無法被銷毀。
- **對應 API 端點**：
  - `GET /api/v1/admin/applications`、`GET /api/v1/admin/applications/{applicationId}`
  - `PUT /api/v1/admin/applications/{applicationId}/status`、`PUT /api/v1/admin/applications/{applicationId}/field-changes/review`
  - `POST /api/v1/applications/{applicationId}/resubmit`（退件修正重送）
  - `GET /api/v1/admin/audit-logs`

<!-- diagram: 09-admin-status-state-machine | 管理員應用審核與緊急斷路狀態機（四狀態） -->
```mermaid
stateDiagram-v2
  [*] --> PendingReview: 開發者建立應用專案 (pending_approval=true)
  PendingReview --> Active: 管理員核准 (擁有者須 Active；application.approve + 核准信)
  PendingReview --> Rejected: 管理員退件 (application.reject + Reason + 退件信)
  Rejected --> PendingReview: 開發者修正重送 (POST .../resubmit)
  Active --> Active: 欄位變更分流 (縮減直生 / 擴張進 FieldChangeStatus=PendingReview)
  Active --> Suspended: 緊急斷路 (單交易作廢全部 API Key / Authorizations / Tokens)
  Suspended --> Active: 管理員解除停用 (擁有者須 Active；application.activate，舊憑證不復原)
```

<!-- diagram: 10-admin-circuit-breaker-audit | 一鍵緊急斷路器與不可篡改 Audit Log -->
```mermaid
sequenceDiagram
  autonumber
  actor Admin as 平台管理員
  participant AW as admin-web (8093)
  participant AA as admin-api
  participant DB as PostgreSQL (OpenIddict + audit_logs)

  Admin->>AW: 選擇涉嫌濫用的應用，填寫停用原因送出
  AW->>AA: PUT /api/v1/admin/applications/{id}/status { status: "Suspended", reason: "..." }
  AA->>AA: 驗證 JWT 同時具 admin_api scope 與 role == "admin"

  rect rgba(184, 92, 62, 0.1)
    Note over AA,DB: 單一 ACID 交易執行緊急斷路
    AA->>DB: 1. 鎖擁有者會員列與 Application 列，改為 Suspended
    AA->>DB: 2. 整批作廢該 App 全部 API Keys
    AA->>DB: 3. 整批撤銷 OpenIddict Authorizations 與 Tokens
    AA->>DB: 4. 標記 OAuth Client Properties["suspended"] = true
    AA->>DB: 5. 寫入 audit_logs (action="application.suspend", 統計數, X-Forwarded-For IP)
    DB-->>AA: Commit 成功
  end

  AA-->>AW: 200 OK { application, circuitBreaker: { revokedApiKeys, revokedAuthorizations, revokedTokens } }

  Note over AA,DB: 事後任何人嘗試竄改稽核紀錄
  AA--xDB: UPDATE / DELETE / TRUNCATE audit_logs
  DB-->>AA: PostgreSQL Trigger 拒絕並拋出錯誤
```

---

### 場景 10：社群登入、同 Email 綁定規則與無密碼會員（ADR 0014）

會員在登入頁選擇 Google 或 Microsoft。身分以（提供者, `sub`）為準；只有「提供者回報 Email 已驗證」且「本站同 Email 會員的 Email 也已驗證」才會自動綁定（Microsoft 一律視為未驗證）。社群登入仍須通過會員自己的 2FA。

```mermaid
flowchart TD
  A[登入頁選擇社群登入] --> B[提供者驗證，回呼 identity-api]
  B --> C{已有此 提供者+sub 的綁定？}
  C -- 是 --> L[登入後處理：退避、2FA、登入紀錄]
  C -- 曾被解除 --> R[link-required：先以原方式登入再綁定]
  C -- 否 --> D{本站有同 Email 會員？}
  D -- 是，兩邊 Email 皆已驗證 --> L
  D -- 是，其他情況 --> R
  D -- 否 --> E{提供者有可用 Email？}
  E -- 是 --> F[自動建立無密碼會員]
  F --> L
  E -- 否 --> G[補填 Email 並驗證]
  G --> F
  L --> H[Session Cookie，導回 returnUrl]
```

無密碼會員做改 Email、改手機、設定或關閉 2FA、登出所有裝置、解除綁定時收到 `password-not-set`，須先以 Email 驗證碼設定密碼。解除綁定需要目前密碼並採軟刪除，同一個社群帳號之後登入只會得到 `link-required`。

---

## 五、架構決策紀錄（ADR）與規格索引

### 5.1 ADR 總覽（`docs/adr/`）

| 編號 | 核心決策摘要 | 參考文件 |
|---|---|---|
| **ADR 0001** | 後端測試全面採用 BDD + `WebApplicationFactory` + Testcontainers (PostgreSQL) | `docs/adr/0001-bdd-and-testcontainers-for-api-testing.md` |
| **ADR 0002** | 導入資料庫 `SecurityStamp`，變更／重設密碼即刻使全裝置 Session 與歷史 Token 失效 | `docs/adr/0002-security-stamp-for-session-revocation.md` |
| **ADR 0003** | 採用 Transactional Outbox Pattern 保證驗證信與重設信至少派發一次 | `docs/adr/0003-transactional-outbox-for-email-notifications.md` |
| **ADR 0004** | OAuth 授權一律走瀏覽器 302 重定向；Grant Consent 歸授權中心、Revoke 歸會員中心 | `docs/adr/0004-oauth-redirection-and-consent-boundary.md` |
| **ADR 0005** | 選用 OpenIddict 建構 OAuth 2.1 / OIDC 伺服器並以非對稱 RS256 / JWKS 簽章 | `docs/adr/0005-openiddict-framework-and-jwt-jwks-tokens.md` |
| **ADR 0006** | 單一 PostgreSQL 共享實體資料庫 + 分服務 Migration 表 + Vue SPA 加密 Consent Ticket | `docs/adr/0006-auth-server-architecture-and-consent-flow.md` |
| **ADR 0007** | 開發者與管理後台採 Dogfooding 授權登入；S2S 支援 Client Credentials 與 HMAC 雙軌 | `docs/adr/0007-oauth-admin-portal-and-server-to-server-auth.md` |
| **ADR 0008** | Member API 採 Cookie + Bearer 雙軌鑑權、高敏操作隔離與 Write-Once 屬性補填 | `docs/adr/0008-member-api-protection-and-native-app-auth.md` |
| **ADR 0009** | 整合標準 SMTP 協議與容器化 Mailpit 攔截開發／測試郵件 | `docs/adr/0009-mailpit-and-smtp-email-delivery.md` |
| **ADR 0010** | 整合三竹簡訊（Mitake SMS）與容器化虛擬 SMSpit 攔截 6 碼 OTP | `docs/adr/0010-mitake-sms-and-virtual-sms-gateway.md` |
| **ADR 0011** | 身分核心深度模組化（Deep Modules）與共用程式庫接縫整併（`apps/auth-shared`） | `docs/adr/0011-auth-deep-modules-and-seam-consolidation.md` |
| **ADR 0012** | 自選二階段驗證（TOTP／Email OTP）與伺服器端 Session，可列出並單獨登出裝置；第三方 Token 規則由 ADR 0018 取代 | `docs/adr/0012-two-factor-and-server-side-sessions.md` |
| **ADR 0013** | 授權中心併入身分服務（現名 `identity-api`），對外網域、issuer 與端點路徑不變，維持單一 PostgreSQL | `docs/adr/0013-merge-auth-server-into-member-api.md` |
| **ADR 0014** | 社群登入：身分以（提供者, sub）為準、驗證過才自動綁定（Microsoft 一律未驗證）、無密碼會員先設定密碼、解除綁定採軟刪除 | `docs/adr/0014-social-login-identity-and-linking.md` |
| **ADR 0015** | 以「帳號＋來源 IP」指數退避與跨 IP 累計停用密碼登入，取代帳號鎖定 | `docs/adr/0015-login-backoff-replaces-lockout.md` |
| **ADR 0016** | 既有帳號的登入失敗與密碼異動永久寫入管理稽核紀錄，平台管理員可查 | `docs/adr/0016-permanent-password-audit-trail.md` |
| **ADR 0017** | 員工帳號密碼改由自建 OpenLDAP 管理；新增 `employee`、`super_admin` 角色與停權 | `docs/adr/0017-openldap-for-staff-accounts-and-super-admin.md` |
| **ADR 0018** | 第三方 Token 綁定會員 Session，登出、切換帳號或 Session 過期即失效 | `docs/adr/0018-bind-third-party-tokens-to-session.md` |

### 5.2 OpenAPI 規格與細部規格索引（`docs/specs/`）

| 類型 | 檔案路徑 | 說明 |
|---|---|---|
| **OpenAPI（統合）** | `docs/specs/auth-platform-all-v1.yaml` | 由 `npm run docs:build` 自動合併 4 個服務產出 |
| **OpenAPI（Member）** | `docs/specs/identity-api-v1.yaml` | 會員註冊、雙軌登入、OTP、Cookie/JWT 個人檔案、已連結應用 |
| **OpenAPI（Auth）** | `docs/specs/auth-server-v1.yaml` | OIDC Discovery、JWKS、PKCE `/connect/authorize`、Token、UserInfo、Revocation、Consent |
| **OpenAPI（Developer）** | `docs/specs/developer-api-v1.yaml` | 開發者應用管理、OAuth Client、雙 Secret、API Key、M2M Echo |
| **OpenAPI（Admin）** | `docs/specs/admin-api-v1.yaml` | 管理員全域審核、緊急斷路器、不可篡改稽核紀錄 |
| **核心狀態機總覽** | `docs/state-machines.md` | 12 組核心領域狀態機與實作級轉換表 |
| **詳細功能規格** | `docs/specs/*.md` | 涵蓋會員中心、開發者後台、第三方會員資料欄位授權、Phase 3 雙軌鑑權、Mailpit、SMSpit、E2E 套件等 |

---

## 六、本機啟動、測試與文件再生指令

### 6.1 啟動全套服務與驗收

```bash
# 1. 啟動 10 個容器（含 PostgreSQL、Mailpit、SMSpit、OpenLDAP、3 後端、3 前端）
docker compose up -d --build
docker compose ps

# 2. 若需用本機瀏覽器開啟各站點，設定本機網域解析
echo "127.0.0.1 member.1111.com.tw auth.1111.com.tw developer.1111.com.tw admin.1111.com.tw" | sudo tee -a /etc/hosts

# 3. 執行後端 BDD + Testcontainers 全套測試
dotnet test AuthPlatform.slnx -m:1

# 4. 執行全鏈路自動化煙霧測試
bash scripts/oauth-smoke-test.sh

# 5. 執行 Playwright 瀏覽器 E2E 測試：不可對上面啟動的主環境執行
# 依 README.md「執行瀏覽器端到端測試」啟動隔離環境並設定 E2E_* 後，再執行
npm run test:e2e
```

### 6.2 更新文件並重新產生整合 HTML（資料驅動流程）

未來只要修改下列任一來源檔案，即可一鍵再生：
1. 編輯導讀內容、表格或 Mermaid 流程圖：`docs/auth-platform-guide.md`
2. 編輯核心狀態機文件與狀態轉換表：`docs/state-machines.md`
3. 編輯任一服務 OpenAPI 規格：`docs/specs/identity-api-v1.yaml`、`docs/specs/auth-server-v1.yaml`、`docs/specs/developer-api-v1.yaml`、`docs/specs/admin-api-v1.yaml`
4. 執行建置指令：

```bash
# 使用預設配色（#1 通用平衡：暖白紙感 / 深石墨）
npm run docs:build

# 列出全部 30 組 /to-html 亮暗雙主題配色
node scripts/build-docs.mjs --list-themes

# 指定建置預設配色（支援編號、slug 或中文名稱，例如 nord / 10 / 東京夜色）
node scripts/build-docs.mjs --theme nord
```

腳本（`scripts/build-docs.mjs` + `scripts/docs-themes.mjs`）會自動完成：
- 驗證並合併 4 份 OpenAPI YAML → 輸出 `docs/specs/auth-platform-all-v1.yaml`
- 編譯 `docs/auth-platform-guide.md`、`docs/state-machines.md` 與全部 OpenAPI 規格 → 輸出單檔整合網頁 `docs/auth-platform-spec-guide.html`（含導讀指南／狀態機總覽／OpenAPI 三頁籤、30 組頁內即時切換亮暗雙主題與 Scalar、Redoc、Stoplight Elements、RapiDoc、Swagger UI 5 套 API 檢視器）
