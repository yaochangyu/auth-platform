# C4 Level 1：系統脈絡圖（System Context）

<!-- diagram: c4-01-context | 系統脈絡圖（C4 Level 1） -->
```mermaid
C4Context
  title System Context - Auth Platform（統一身分與授權平台）

  Person(member, "會員", "自然人；註冊、登入、管理個人資料與已連結應用")
  Person(developer, "開發者", "申請並管理串接的應用程式與金鑰")
  Person(admin, "系統管理員", "審核應用、啟動斷路器、查稽核紀錄")

  System(platform, "Auth Platform", "OAuth 2.1 / OIDC 身分識別中心與開發者／管理後台")

  System_Ext(thirdApp, "第三方應用 / 伺服器", "經會員同意取得 email、nickname，或以 API Key 做 S2S")
  System_Ext(smtp, "SMTP 郵件服務", "寄送驗證信、密碼重設、審核結果通知")
  System_Ext(sms, "三竹簡訊 (Mitake)", "寄送手機驗證簡訊")
  System_Ext(maxmind, "MaxMind GeoLite2", "離線 IP 地理資料庫，供登入紀錄定位")

  Rel(member, platform, "註冊、登入、同意授權", "HTTPS")
  Rel(developer, platform, "管理應用與金鑰", "HTTPS")
  Rel(admin, platform, "審核與停用應用", "HTTPS")
  Rel(thirdApp, platform, "以 OAuth 取得權杖／以 HMAC 簽章呼叫", "HTTPS")
  Rel(platform, smtp, "寄送通知信", "SMTP")
  Rel(platform, sms, "寄送簡訊 OTP", "HTTP")
  Rel(platform, maxmind, "查詢 IP 所在地", "本機 .mmdb 檔")
```

| 外部元素 | 說明 | 來源 |
|---|---|---|
| SMTP | 開發環境為 Mailpit（`1025`/`8025`） | ADR 0009 |
| 簡訊 | 開發環境為 smspit（`8026`）虛擬閘道 | ADR 0010 |
| GeoIP | 缺檔時地點顯示「未知」，不影響登入 | `docs/geoip-setup.md` |
