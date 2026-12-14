# 0013. 將 auth-server 併入 member-api（單一身分服務）

- **狀態 (Status)**: 已採納 (accepted)；取代 ADR 0006 第 1 節「共用資料庫，獨立 DbContext」中「兩個服務共用資料庫」的部分，其餘（Consent 流程、權杖、金鑰、端點）仍有效
- **日期 (Date)**: 2026-12-14

## 背景脈絡 (Context)

auth-server 與 member-api 目前是兩個服務，卻共用 Cookie（Data Protection 金鑰環）與同一個 PostgreSQL 資料庫，且依賴是雙向的：

- auth-server → member-api 的資料：每次授權與換 token 都經 `IMemberDirectory`、`ISessionDirectory` 直接查 `members`、Session 表（ADR 0012 的唯讀接縫）。
- member-api → auth-server 的資料：登出所有裝置、改密碼時以 SQL 撤銷 `openiddict_*`；已連結應用程式的清單與撤銷（#91）也讀寫這些表。

討論過三條路：(1) 合併；(2) 維持兩個服務、承認共用資料庫；(3) 真正分庫，兩個方向都改成內部 API（或 ORY 式的單向拆分）。市面上成熟的產品（Keycloak、Auth0、Duende、Entra）都把使用者、Session、授權、token 放在同一個系統；唯一真正拆開的 ORY（Kratos＋Hydra）也是單向依賴。本專案兩個服務的可用性本來就綁在一起，拆開沒有換到隔離，只增加網路呼叫、快取與失敗模式。

## 決策 (Decision)

1. **合併成單一身分服務**：auth-server 的 OpenIddict 伺服器、Consent 流程、金鑰與協定端點併入 member-api 的同一個 ASP.NET Core 主機。對外網域（`auth.1111.com.tw`）、OIDC issuer 與端點路徑不變。
2. **服務名稱合併時沿用 `member-api`**，之後另開工單改名為 `identity-api`（純機械式搬移，不混入邏輯變更）。
3. **資料庫**：維持單一 PostgreSQL；兩個 DbContext（`MemberApiDbContext`、`AuthServerDbContext`）與各自的 Migration 記錄先保留，避免搬移既有資料表。之後視需要再合併。
4. **接縫**：`IMemberDirectory`、`ISessionDirectory` 改為進程內實作（不再是跨服務 SQL）；介面保留，供日後分離時替換。
5. **撤銷與授權查詢**：以 OpenIddict 的 `IOpenIddictAuthorizationManager`、`IOpenIddictTokenManager` 取代手寫 SQL，移除對 `UndefinedTable` 的例外吞掉。
6. **developer-api、admin-api 暫不處理**：它們目前直接讀寫 `openiddict_*`（OAuth Client 管理、斷路器），維持與身分服務共用資料庫；是否改走 API 另案評估。

## 後果 (Consequences)

- 優點：去除雙向依賴與跨服務 SQL；撤銷可與業務變更放進同一個交易；少一個要部署與監控的服務。
- 代價：token 簽發與會員功能共用同一個程序與發版節奏；OIDC 端點的流量與會員 API 共用資源（必要時可水平擴充整個服務）。
- 風險：合併是大範圍搬移，需確保 `AuthServer.Tests` 的情境全數搬進單一測試主機後仍通過；Cookie 與 Data Protection 設定原本就一致，不應有行為變化。
- 行為變更：授權請求改走會員中心的 Cookie 方案，視為 Session 活動（最後活動時間超過 5 分鐘才更新），不再是 ADR 0012 所述的「授權端只讀」；其餘 Session 有效條件不變。
- 部署：容器同時監聽 8080（會員中心 API）與 8091（授權端點）；`auth.1111.com.tw` 指向同一個服務。種子 Client 每次啟動都會更新，以資料庫 Advisory Lock 序列化，避免多實例同時啟動死結。

## 後續：改名（#95）

已將 `member-api` 改名為 `identity-api`（目錄、專案、命名空間、測試專案、compose 服務、nginx、OpenAPI 檔名 `identity-api-v1.yaml`）。刻意保留不改的：連線字串鍵 `MemberApiDb` 與資料庫名稱 `member_api`（改名會讓既有開發資料與部署設定失效，另案處理）。Docker 開發環境需重新 `docker compose up -d --build --remove-orphans`，舊的 `member-api` 容器會成為孤兒。

## 後續：developer-api／admin-api 的 openiddict 存取評估（#96）

**已知事實**
- developer-api 以 OpenIddict EF Store（`OpenIddictStoreContext`）加共用函式庫 `auth-shared` 的 `ClientSecretSet` 管理 OAuth Client；admin-api 的 `ApplicationStatusService` 讀寫同一組資料表做停用／核准（斷路器）。兩者都不碰會員資料。
- 授權端點對 Client 的停用、待核准、多組 Secret 判斷都讀 `openiddict_applications` 的 `properties`，是三個服務共同的資料契約，由 `auth-shared` 封裝。

**選項**
1. 維持共用資料庫（現況）：零新增介面；代價是三個服務共享 `openiddict_*` 結構，OpenIddict 升版需同步三處。
2. 改走身分服務的內部管理 API：結構只有一處擁有者；代價是新增服務間驗證（M2M）、失敗模式與一整組 Client 管理端點，且斷路器要即時生效，等於把同步 SQL 換成同步 HTTP。

**決策**：維持選項 1。理由是目前只有「Client 管理」一類資料共享，且已由 `auth-shared` 集中封裝；改 API 的成本與風險大於收益。

**重新評估的觸發條件**：developer-api／admin-api 需部署到不同資料庫或網路區段；OpenIddict 升版造成多服務同步困難；或 Client 管理出現需要身分服務內部規則（例如核准流程）才能保證的不變條件。屆時另開工單。
