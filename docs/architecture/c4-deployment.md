# C4 Deployment：docker compose 部署

<!-- diagram: c4-05-deployment | docker compose 部署圖 -->
```mermaid
C4Deployment
  title Deployment Diagram - docker compose（開發／示範）

  Deployment_Node(browser, "使用者瀏覽器", "Chrome / Firefox") {
    Container(spa, "SPA", "Vue 3", "member / developer / admin")
  }

  Deployment_Node(host, "Docker Host", "docker compose") {
    Deployment_Node(nMember, "member-web", "nginx :8080") {
      Container(memberWeb, "member-web", "Vue 3", "member.1111.com.tw")
    }
    Deployment_Node(nDevWeb, "developer-web", "nginx :8092") {
      Container(developerWeb, "developer-web", "Vue 3", "developer.1111.com.tw")
    }
    Deployment_Node(nAdmWeb, "admin-web", "nginx :8093") {
      Container(adminWeb, "admin-web", "Vue 3", "admin.1111.com.tw")
    }
    Deployment_Node(nId, "identity-api", ".NET 10 :8080 / :8091") {
      Container(identityApi, "identity-api", "ASP.NET Core", "auth.1111.com.tw")
    }
    Deployment_Node(nDev, "developer-api", ".NET 10") {
      Container(developerApi, "developer-api", "ASP.NET Core", "")
    }
    Deployment_Node(nAdm, "admin-api", ".NET 10") {
      Container(adminApi, "admin-api", "ASP.NET Core", "")
    }
    Deployment_Node(nPg, "postgres", "postgres:16-alpine") {
      ContainerDb(db, "member_api", "PostgreSQL", "共用資料庫")
    }
    Deployment_Node(nVol, "Volumes", "dp-keys / auth-keys / postgres-data / ldap-config / ldap-data / ldap-pki / ldap-client") {
      Container(keys, "金鑰與資料", "Docker volume", "")
    }
    Deployment_Node(nLdap, "openldap", "slapd :636（不對主機開 port）") {
      ContainerDb(ldap, "員工目錄", "OpenLDAP", "員工密碼與密碼政策")
    }
    Deployment_Node(nMail, "mailpit", ":1025 / :8025") {
      Container(mailpit, "Mailpit", "axllent/mailpit", "開發用 SMTP")
    }
    Deployment_Node(nSms, "smspit", ":8026") {
      Container(smspit, "smspit", "tools/smspit", "虛擬簡訊閘道")
    }
  }

  Rel(spa, memberWeb, "載入", "HTTP")
  Rel(spa, identityApi, "API / OAuth", "HTTP")
  Rel(spa, developerApi, "API", "HTTP")
  Rel(spa, adminApi, "API", "HTTP")
  Rel(identityApi, db, "讀寫", "Npgsql")
  Rel(identityApi, ldap, "員工認證與帳號管理", "LDAPS")
  Rel(identityApi, keys, "讀金鑰、CA 與服務密碼")
  Rel(ldap, keys, "目錄與憑證")
  Rel(developerApi, db, "讀寫", "Npgsql")
  Rel(adminApi, db, "讀寫", "Npgsql")
  Rel(identityApi, mailpit, "寄信", "SMTP")
  Rel(identityApi, smspit, "寄簡訊", "HTTP")
```

> 服務依賴順序：postgres → identity-api（healthy）→ developer-api / admin-api → 各自的 web。
