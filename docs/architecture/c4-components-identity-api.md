# C4 Level 3：identity-api 元件圖

<!-- diagram: c4-03-components-identity-api | identity-api 元件圖（C4 Level 3） -->
```mermaid
C4Component
  title Component Diagram - identity-api

  Container(memberWeb, "member-web", "Vue 3", "會員中心 SPA")
  Container_Ext(client, "OAuth Client", "第三方 / developer-web / admin-web")
  ContainerDb(db, "PostgreSQL", "PostgreSQL", "members, sessions, openiddict_*")
  Container_Ext(mail, "SMTP / 簡訊", "Mailpit / Mitake", "")

  ContainerDb(ldap, "openldap", "OpenLDAP", "員工密碼與密碼政策")

  Container_Boundary(api, "identity-api") {
    Component(authCtl, "AuthController", "ASP.NET Controller", "註冊、登入、驗證、重設密碼、2FA")
    Component(memberCtl, "MemberController", "ASP.NET Controller", "個人資料、Session、已連結應用")
    Component(handlers, "Handlers", "Application Service", "LoginHandler、RegisterMemberHandler 等用例")
    Component(domain, "Domain Policies", "純邏輯", "LoginBackoff、Session、NewLocation、LoginAttempt")

    Component(authzCtl, "AuthorizationController", "OpenIddict", "/authorize，PKCE 強制，必要時導向 Consent")
    Component(consentCtl, "ConsentController", "ASP.NET Controller", "取得／提交同意，Scope 只可縮減")
    Component(tokenCtl, "TokenController", "OpenIddict", "換票、Refresh Token 輪替與家族撤銷")
    Component(userInfoCtl, "UserInfoController", "OpenIddict", "依 scope 回傳 email、nickname")
    Component(consentTicket, "ConsentTicketService", "Data Protection", "5 分鐘單次 consent_id")
    Component(seam, "Member / SessionDirectory", "進程內接縫", "IMemberDirectory、ISessionDirectory")
    Component(keyStore, "KeyStore + ClientSeeder", "啟動服務", "RS256 金鑰、JWKS、種子 Client（Advisory Lock）")

    Component(outbox, "EmailDispatchWorker", "BackgroundService", "Outbox 非同步寄信（ADR 0003）")
    Component(purge, "Purge Workers", "BackgroundService", "清除過期記錄與 90 天登入紀錄")
    Component(geo, "MaxMindGeoIpLookup", "MaxMind.GeoIP2", "IP → 國家／城市")
    Component(email, "IEmailSender / ISmsSender", "SMTP / Mitake", "通知發送")
    Component(dbCtx, "MemberApiDbContext + AuthServerDbContext", "EF Core", "兩個 DbContext，各自 Migration")
    Component(directory, "OpenLdapDirectoryService", "LDAPS", "員工認證與帳號管理")
    Component(ldapWorker, "LdapReconciliationWorker", "BackgroundService", "每 5 分鐘比對資料庫與目錄")
  }

  Rel(memberWeb, authCtl, "登入／註冊", "JSON/HTTPS")
  Rel(memberWeb, memberCtl, "會員功能", "JSON/HTTPS")
  Rel(memberWeb, consentCtl, "顯示並提交同意", "JSON/HTTPS")
  Rel(client, authzCtl, "授權請求", "HTTPS")
  Rel(client, tokenCtl, "換票", "HTTPS")
  Rel(client, userInfoCtl, "取得會員資料", "Bearer")

  Rel(authCtl, handlers, "委派")
  Rel(memberCtl, handlers, "委派")
  Rel(handlers, domain, "套用規則")
  Rel(handlers, geo, "解析登入地點")
  Rel(handlers, dbCtx, "讀寫會員與 Outbox")
  Rel(authzCtl, seam, "驗證 Session 與 SecurityStamp")
  Rel(authzCtl, consentTicket, "簽發 consent_id")
  Rel(consentCtl, consentTicket, "驗證並消耗")
  Rel(tokenCtl, keyStore, "以私鑰簽署 JWT")
  Rel(seam, dbCtx, "查詢")
  Rel(dbCtx, db, "SQL")
  Rel(outbox, dbCtx, "讀取待發訊息")
  Rel(outbox, email, "寄送")
  Rel(email, mail, "SMTP / HTTP")
  Rel(purge, dbCtx, "刪除過期資料")
  Rel(handlers, directory, "員工認證與帳號管理")
  Rel(ldapWorker, directory, "讀取條目、補寫差異")
  Rel(ldapWorker, dbCtx, "比對會員、撤銷 Session")
  Rel(directory, ldap, "bind／讀寫", "LDAPS")
```
