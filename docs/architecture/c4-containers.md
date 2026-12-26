# C4 Level 2：容器圖（Container）

auth-server 已依 ADR 0013 併入 `identity-api`，會員 API 與 OAuth 端點在同一程序（8080 / 8091 兩個埠）。

<!-- diagram: c4-02-containers | 容器圖（C4 Level 2） -->
```mermaid
C4Container
  title Container Diagram - Auth Platform

  UpdateLayoutConfig($c4ShapeInRow="3", $c4BoundaryInRow="1")

  Person(member, "會員", "")
  Person(developer, "開發者", "")
  Person(admin, "管理員", "")

  System_Boundary(platform, "Auth Platform") {
    Container(memberWeb, "member-web", "Vue 3, Nginx :8080", "會員中心、登入與 Consent 頁")
    Container(developerWeb, "developer-web", "Vue 3 :8092", "開發者後台 SPA")
    Container(adminWeb, "admin-web", "Vue 3 :8093", "管理員後台 SPA")

    Container(identityApi, "identity-api", "ASP.NET Core 10, OpenIddict", "會員 API :8080 + OAuth/OIDC :8091")
    Container(developerApi, "developer-api", "ASP.NET Core 10", "應用、OAuth Client、API Key")
    Container(adminApi, "admin-api", "ASP.NET Core 10", "應用審核、斷路器、Audit Log")

    ContainerDb(db, "PostgreSQL", "PostgreSQL", "會員、Session、openiddict_*、應用、audit_logs")
    ContainerDb(ldap, "openldap", "OpenLDAP", "員工密碼與密碼政策")
  }

  System_Ext(thirdApp, "第三方應用", "OAuth client / S2S")
  System_Ext(mail, "SMTP / 簡訊閘道", "Mailpit、三竹簡訊")

  Rel(member, memberWeb, "使用", "HTTPS")
  Rel(developer, developerWeb, "使用", "HTTPS")
  Rel(admin, adminWeb, "使用", "HTTPS")

  Rel(memberWeb, identityApi, "會員 API、Consent", "JSON/HTTPS + Cookie")
  Rel(developerWeb, developerApi, "管理應用", "JSON/HTTPS + Bearer")
  Rel(adminWeb, adminApi, "審核應用", "JSON/HTTPS + Bearer")

  Rel(developerApi, identityApi, "驗證 Bearer", "Discovery/JWKS")
  Rel(adminApi, identityApi, "驗證 Bearer", "Discovery/JWKS")

  Rel(identityApi, db, "讀寫", "EF Core")
  Rel(developerApi, db, "讀寫", "EF Core")
  Rel(adminApi, db, "讀寫", "EF Core")
  Rel(identityApi, ldap, "員工認證與帳號管理", "LDAPS")

  Rel(thirdApp, identityApi, "授權碼換票、UserInfo", "OAuth/HTTPS")
  Rel(identityApi, mail, "寄信、簡訊 OTP", "SMTP/HTTP")
```

## 備註

- developer-web、admin-web 以 OAuth 2.1 PKCE 向 `identity-api` 登入（圖中省略，見 [c4-dynamic-oauth-consent.md](c4-dynamic-oauth-consent.md)）。
- 第三方以 HMAC-SHA256 簽章呼叫 `developer-api`（S2S）。
- 審核結果信由 `admin-api` 寫入 `outbox_messages`，由 `identity-api` 寄送。
- 金鑰 Volume（`dp-keys`、`auth-keys`）由三個 API 共用，見 [c4-deployment.md](c4-deployment.md)。
- `auth-shared` 為共用函式庫，不畫成容器。

- `developer-api`、`admin-api` 與 `identity-api` 共用同一個資料庫（ADR 0013 第 6 點，暫不拆分）。
- 三個 API 共用 Data Protection 金鑰與應用名稱，才能解密主網域 `.1111.com.tw` 的 Session Cookie（Silent SSO）。
- `auth-shared` 是共用函式庫，依 C4 慣例不畫成容器之間的依賴箭頭，僅標示於邊界內。
- `demo-hub`（示範站）見 [c4-demo-hub.md](c4-demo-hub.md)。
