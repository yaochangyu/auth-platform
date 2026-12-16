# Demo Hub（示範環境，選配）

`docker-compose.demo.yml` 另外啟動 `demo-hub`（:8094），模擬第三方站台與開發者，串起端對端旅程。

<!-- diagram: c4-06-demo-hub | Demo Hub 示範環境 -->
```mermaid
C4Container
  title Container Diagram - Demo Hub（示範環境）

  Person(visitor, "示範操作者", "")
  Container(demoHub, "demo-hub", "ASP.NET Core 10 + Vue SPA :8094", "模擬第三方站台、開發者登入、收件匣")
  Container(identityApi, "identity-api", "ASP.NET Core 10", "OAuth/OIDC 端點")
  Container(developerApi, "developer-api", "ASP.NET Core 10", "應用與金鑰管理")
  Container_Ext(mailpit, "Mailpit", "axllent/mailpit", "收信 UI / API :8025")

  Rel(visitor, demoHub, "操作", "HTTPS")
  Rel(demoHub, identityApi, "OAuth 授權碼流程", "HTTP :8091")
  Rel(demoHub, developerApi, "建立應用、取得金鑰", "HTTP")
  Rel(demoHub, mailpit, "讀取驗證信", "HTTP")
```
