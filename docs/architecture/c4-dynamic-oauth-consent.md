# C4 Dynamic：第三方應用取得會員 email / nickname

<!-- diagram: c4-04-dynamic-oauth-consent | OAuth 授權碼與 Consent 動態流程 -->
```mermaid
C4Dynamic
  title Dynamic Diagram - OAuth 2.1 授權碼＋Consent 流程

  Container(thirdApp, "第三方應用", "Web / Native", "")
  Container(memberWeb, "member-web", "Vue 3", "登入與 Consent 頁")
  Container(identityApi, "identity-api", "ASP.NET Core 10 + OpenIddict", "")
  ContainerDb(db, "PostgreSQL", "PostgreSQL", "會員、Session、授權")

  Rel(thirdApp, identityApi, "1. GET /authorize（PKCE S256）", "HTTPS")
  Rel(identityApi, memberWeb, "2. 未登入→導向登入；已登入→302 帶 consent_id", "HTTPS")
  Rel(memberWeb, identityApi, "3. 讀取 Consent、提交同意（Scope 只可縮減）", "JSON/HTTPS")
  Rel(identityApi, thirdApp, "4. 302 回 redirect_uri，帶 code", "HTTPS")
  Rel(thirdApp, identityApi, "5. POST /token（code + code_verifier）", "HTTPS")
  Rel(identityApi, db, "6. 驗證授權並寫入 Token", "SQL")
  Rel(thirdApp, identityApi, "7. GET /userinfo（Bearer，15 分鐘 RS256 JWT）", "HTTPS")
```
