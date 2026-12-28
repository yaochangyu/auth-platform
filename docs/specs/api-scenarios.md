由 `scripts/build-docs.mjs` 自動彙整 **Member API**、**Auth Server**、**Developer API** 與 **Admin API** 4 個微服務之 OpenAPI 3.0.3 整合契約。各端點皆已保留獨立 `servers` 定義，支援在檢視器中切換目標伺服器；本頁面同時提供全平台端對端 **API 使用場景** 與呼叫做法對照。

---

### 一、微服務邊界與伺服器位址

| 微服務 | 職責定位 | 本地 Docker Compose 位址 | 正式環境位址 |
|---|---|---|---|
| **Member API** | 自然人會員註冊、驗證、雙軌登入、SMS OTP、個人檔案、已連結應用管理 | `http://member.1111.com.tw:8080` | `https://member.1111.com.tw` |
| **Auth Server** | OAuth 2.1 / OIDC 核心授權伺服器（PKCE、Consent Ticket、Token 輪替、UserInfo、JWKS） | `http://auth.1111.com.tw:8091` | `https://auth.1111.com.tw` |
| **Developer API** | 開發者應用申請與退件重送、OAuth Client 設定、雙 Secret 平滑輪替、API Key 與 M2M HMAC | `http://developer.1111.com.tw:8092` | `https://developer.1111.com.tw` |
| **Admin API** | 平台管理員全域應用審核、退件、一鍵緊急斷路器與不可篡改稽核紀錄查詢 | `http://admin.1111.com.tw:8093` | `https://admin.1111.com.tw` |

---

### 二、4 種鑑權與驗簽機制速查

| 機制名稱 | 適用端點範圍 | 傳遞方式與安全規則 |
|---|---|---|
| **FirstPartyCookie** | Member API 高敏端點（改密碼、已連結應用檢視/撤銷）、Auth Server `/connect/authorize` Silent SSO | 由 `.AspNetCore.Cookies`（HttpOnly / `.1111.com.tw` 共享主域）乘載，Data Protection 金鑰跨容器共享，每次驗證核對 `SecurityStamp` |
| **Bearer JWT (RS256)** | Member API `/api/v1/member/profile`、Developer API（`/api/v1/applications/**`）、Admin API（`/api/v1/admin/**`） | `Authorization: Bearer <access_token>`（15 分鐘無狀態 JWT，停用加密以利各服務透過 `JWKS` 離線驗簽）；Admin API 強制要求同時具備 `admin_api` scope 與 `role=admin` 或 `super_admin`（後者須已啟用二階段驗證） |
| **OAuth Client Secret** | Auth Server `/connect/token`、`/connect/revocation` | 機密型（Confidential）Client 透過 `client_secret_basic` 或 `client_secret_post` 提交；支援同時最多 2 把有效金鑰平滑輪替 |
| **HMAC-SHA256 API Key** | Developer API S2S 端點（`POST /api/v1/m2m/echo`） | HTTP Header 帶 `X-Api-Key`、`X-Timestamp`（`±5 分鐘` 時間窗）與 `X-Signature`（需 API Key 與所屬應用皆為 `Active`） |

---

### 三、10 大完整端對端 API 使用場景

#### 場景 1｜會員雙軌註冊、Email 驗證與手機 SMS OTP 綁定

- **適用角色**：新自然人會員（`member-web` 或第一方前端）
- **前置條件**：會員具備可收信 Email 與可收簡訊手機號碼（本機由 Mailpit / SMSpit 攔截）
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `POST /api/v1/auth/register` | Member API | 匿名 | 僅送 `email`，建立 24 小時註冊驗證權杖與 Outbox 寄信；不論是否已註冊一律回 `200` 固定訊息（已有帳號者寄通知信） |
| 2 | `POST /api/v1/auth/register/complete` | Member API | 匿名 | 提交權杖、密碼、確認密碼、暱稱與選填手機號碼，核銷權杖並建立 `Active` 會員（`410 Gone` 若逾期，非 Pending 重複回 `409`） |
| 3 | `POST /api/v1/auth/login` | Member API | 匿名 | 以 Email + 密碼登入，簽發 `.AspNetCore.Cookies`（Domain `.1111.com.tw`）與 `SecurityStamp` |
| 4 | `POST /api/v1/auth/send-sms-otp` | Member API | 匿名 / Cookie | 發送 6 碼簡訊 OTP（效期 5 分鐘），同號碼同用途設 **60 秒** 冷卻並自動作廢舊碼 |
| 5 | `POST /api/v1/auth/verify-phone` | Member API | Cookie（綁定時） | 驗證碼錯誤上限 **5 次**（滿 5 次回 `400 sms-otp-max-attempts`）；成功且已登入時寫入 `phone_number` 與 `phone_verified_at` |

---

#### 場景 2｜雙軌登入、防暴力破解退避、登出與密碼異動（Security Stamp 秒級撤銷）

- **適用角色**：已啟用會員（多裝置瀏覽器與 App 併用情境）
- **前置條件**：會員狀態為 `Active`
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `POST /api/v1/auth/login` | Member API | 匿名 | 同一帳號＋IP 第 4 次起失敗須等待（5 秒、30 秒、5 分鐘；等待中回 `429` 且不比對密碼）；跨 IP 累計 **100 次** 停用密碼登入（`403`），重設密碼解除；登入成功歸零 |
| 1a | `POST /api/v1/auth/expired-password`、`GET /api/v1/member/password/status` | Member API | 匿名（票證）／`FirstPartyCookie` | 密碼超過 180 天：登入回 `403 password-expired` 附 10 分鐘單次票證，改密碼後直接登入；到期前 14 天起提示。密碼登入的 Session 到期期間不發新的 OAuth 授權、不可做敏感操作。新密碼不可與目前及前 3 次相同；登入失敗與密碼異動永久寫入稽核 |
| 2 | `POST /api/v1/auth/logout` | Member API | Cookie | 清除瀏覽器 `.AspNetCore.Cookies` 結束 SSO 會話 |
| 3 | `POST /api/v1/auth/forgot-password` | Member API | 匿名 | 同一 Email **60 秒** 冷卻（不論是否已註冊，回應一致）；一般會員產生 **15 分鐘** 重設 Token，存量 `Pending` 會員改寄註冊驗證信並共用 60 秒註冊冷卻，皆透過 Outbox 派發 |
| 4 | `POST /api/v1/auth/reset-password` | Member API | 匿名 | 逾期回 `410 Gone`；重設成功時刷新 `SecurityStamp` 並整批撤銷該會員全裝置 OAuth Token |
| 5 | `PUT /api/v1/member/password` | Member API | `FirstPartyCookie` | 驗證舊密碼並更換新密碼；強制刷新 `SecurityStamp` 使其他裝置 Cookie 立即失效並撤銷所有 Token（Bearer JWT 呼叫回 `403`） |
| 6 | `POST /api/v1/member/sessions/logout-all` | Member API | `FirstPartyCookie` | 重新輸入目前密碼後，撤銷除目前這台外的所有 Session（含行動端）與該會員的第三方 OAuth Token／Authorization，並寄 Email 通知；**不**刷新 `SecurityStamp`，目前這台維持登入 |
| 7 | `GET /api/v1/member/sessions`、`DELETE /api/v1/member/sessions/{sessionId}` | Member API | `FirstPartyCookie` | 列出登入中的裝置（含地點與裝置、標示目前這台）；單獨登出非目前裝置，該裝置的 Cookie 或行動端 Bearer 下一次請求立即 `401`；登出目前這台回 `400`，不存在或非本人回 `404` |
| 8 | `GET /api/v1/member/login-attempts` | Member API | `FirstPartyCookie` | 近 90 天登入紀錄（含失敗、完整 IP、地點、裝置），僅本人 |
| 9 | `PATCH /api/v1/member/profile`（`displayName`）| Member API | 第一方 Cookie，或第一方 Client 具 `profile` 範疇的 Bearer；第三方一律 `403` | 編輯顯示名稱（1–50 字，去除前後空白後不可為空白） |
| 10 | `POST /api/v1/member/email-change`、`POST /api/v1/auth/confirm-email-change` | Member API | `FirstPartyCookie`／匿名（權杖） | 重新輸入密碼後對新 Email 寄確認信（60 秒冷卻、24 小時有效、單次）；確認前不生效，確認後換成新 Email 並通知舊 Email；新 Email 已被使用回 `409` |
| 11 | `PUT /api/v1/member/phone` | Member API | `FirstPartyCookie` | 重新輸入密碼並通過新手機簡訊驗證後綁定／變更手機，成功後寄 Email 通知（手機只顯示末三碼）；`POST /api/v1/auth/verify-phone` 不再寫入會員資料 |
| 12 | `GET /api/v1/member/two-factor`、`POST …/two-factor/totp/setup`、`…/totp/enable`、`…/recovery-codes`、`…/disable` | Member API | `FirstPartyCookie` | Authenticator（TOTP）綁定：設定需密碼、啟用需先輸入正確驗證碼並一次性取得 10 組復原碼；關閉需密碼＋第二因子（錯誤與密碼登入共用退避與累計）；密鑰加密儲存、復原碼只存雜湊 |
| 13 | `POST /api/v1/auth/login`（已啟用 2FA 回 `202`）、`POST /api/v1/auth/login/two-factor` | Member API | 匿名 | 密碼通過後只發 5 分鐘、單次、綁定會員與回跳目標的待驗證票證，不建 Session；第二因子（TOTP 或復原碼）正確才建立 Session；失敗計數以會員為單位，與密碼失敗共用，重新輸入密碼不歸零，退避與累計同密碼登入；登入紀錄方式為 `two-factor` |
| 14 | `POST /api/v1/member/two-factor/email-otp/send`、`…/email-otp/enable`、`…/email-otp/disable`、`POST /api/v1/auth/login/two-factor/email-otp` | Member API | Session Cookie／票證 | 綁定與解除 Email 驗證碼，可與 Authenticator 並存；登入預設 Authenticator，可切換為 Email 驗證碼；每分鐘最多 1 封、10 分鐘過期、新碼作廢舊碼、只存雜湊；錯誤與其他第二因子共用退避與累計；只綁 Email 驗證碼時介面須揭露信箱被盜風險 |
| 15 | `POST /api/v1/auth/login/two-factor`（`trustDevice`）、`POST /api/v1/auth/login`（帶 `trusted_device` Cookie） | Member API | 匿名＋信任裝置 Cookie | 通過 2FA 後勾選信任此裝置，30 天內免再驗證；信任記錄只存雜湊並搭配獨立長效 Cookie；改密碼、重設密碼、登出所有裝置、2FA 完全關閉時清除所有信任記錄 |

---

#### 場景 3｜網頁端 Silent SSO ＋ OAuth 2.1 PKCE (`S256`) ＋ 5 分鐘加密 Consent Ticket

- **適用角色**：第一方網頁應用（`developer-web` / `admin-web`）或第三方 Web Client
- **前置條件**：應用專案狀態為 `Active`；已設定允許的 `redirect_uris`
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `GET /.well-known/openid-configuration` | Auth Server | 匿名 | 探索 `authorization_endpoint`、`token_endpoint`、`jwks_uri`、`userinfo_endpoint` 與支援的 `S256` PKCE 方法 |
| 2 | `GET /connect/authorize` | Auth Server | Cookie（`FirstPartyCookie`） | 須帶 `code_challenge` 與 `code_challenge_method=S256`。若已存在有效授權則直接 302 回傳授權碼（Silent SSO）；否則簽發 **5 分鐘** 加密 `consent_id` 導向 `member-web` |
| 3 | `GET /api/v1/oauth/consent/{consentId}` | Auth Server | Cookie | 會員中心唯讀查詢即時查詢的應用名稱、票證快照內的逐欄申請清單（必要/選填、目的與「尚未填寫」標記）與請求 Scopes（**不消費**票證；逾 5 分鐘或舊格式回 `400`） |
| 4 | `POST /api/v1/oauth/consent/{consentId}` | Auth Server | Cookie | 記憶體 `TryConsume` 原子單次消費；僅記錄票證快照顯示過的欄位、必要／選填與目的（必要不可取消、選填可取消），再導回 `/connect/authorize`（若同意期間發生需重問的變更則再次詢問，否則簽發 1 分鐘 AuthCode；若 `deny` 原授權不受影響） |
| 5 | `POST /connect/token` | Auth Server | Client Secret / Public + `code_verifier` | `grant_type=authorization_code`（與 `refresh_token` 續約）換發 RS256 Access Token（15m）、ID Token（第三方 `email` / `email_verified` 套用欄位授權過濾）與 Refresh Token（30d） |
| 6 | `GET` / `POST /connect/userinfo` | Auth Server | Bearer JWT | 第三方 Token 與 `GET /api/v1/member/profile` 共用欄位過濾規則，僅回傳「應用生效核准且會員已同意未收回」的欄位（未填寫回傳 `null`） |

---

#### 場景 4｜Refresh Token 輪替（RTR）、重放偵測與主動撤銷

- **適用角色**：長期維持登入狀態之網站後端（BFF）或行動裝置 App
- **前置條件**：持有先前由 `/connect/token` 簽發且尚未過期（30 天滑動效期，且授權當下的會員 Session 仍有效：未登出、閒置未滿 14 天、建立未滿 30 天）之 Refresh Token
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `POST /connect/token` | Auth Server | Client 憑證（Confidential） | 傳入 `grant_type=refresh_token`；原 RT 標記為 `redeemed` 並簽發全新 Access Token ＋ Refresh Token（**RTR 單次使用**） |
| 2 | 重放防禦機制（同端點自動觸發） | Auth Server | — | 設定 `ReuseLeeway = TimeSpan.Zero`：若歷史已 `redeemed` 的 RT 遭重送，立即將同 `authorization_id` 家族全部 Token 與 Authorization 設為 `revoked` |
| 3 | `POST /connect/revocation` | Auth Server | Client 憑證 | 遵循 **RFC 7009** 主動提交欲作廢之 Refresh Token（登出或使用者中斷連線時呼叫） |

---

#### 場景 5｜Native App（iOS/Android）授權、Member API 雙軌鑑權與屬性增量補填

- **適用角色**：原生行動應用（`Public` OAuth Client）與第一方會員中心
- **前置條件**：App 以系統瀏覽器完成 PKCE Authorization Code 流程並取得 Access Token（RS256 JWT）
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `GET /.well-known/jwks.json` | Auth Server | 匿名 | 供後端資源伺服器（如 Member API）下載非對稱公鑰進行離線 RS256 JWT 驗簽 |
| 2 | `GET /api/v1/member/profile` | Member API | **Cookie 或 Bearer JWT** | 雙軌鑑權讀取會員基本檔案；第三方 Token 與 `/connect/userinfo` 共用逐欄授權過濾規則（僅回傳生效核准且會員同意未收回的欄位，不回傳內部狀態欄位） |
| 3 | `PATCH /api/v1/member/profile` | Member API | **第一方 Cookie，或第一方 Client 具 `profile` 範疇的 Bearer；第三方一律 `403`** | 增量更新個人屬性；**`birthday` 具備 Write-Once 防弊鎖定**，初次寫入後不可修改為不同日期（否則回 `409 Conflict`） |
| 4 | `GET /api/v1/member/connected-apps` | Member API | **`FirstPartyCookie` 專用** | 查詢會員已授權之第三方應用與已同意欄位清單；**安全隔離：持 Bearer Token 呼叫一律回 `403`** |
| 5 | `DELETE /api/v1/member/connected-apps/{appId}/fields/{field}` | Member API | **`FirstPartyCookie` 專用** | 個別收回選填欄位並立即生效（必要欄位不可單獨收回，回 `400`） |
| 6 | `DELETE /api/v1/member/connected-apps/{appId}` | Member API | **`FirstPartyCookie` 專用** | 撤銷該會員對此應用的 OpenIddict 授權與其下所有 Token |

---

#### 場景 6｜開發者應用申請、OAuth Client 設定與雙金鑰零停機平滑輪替

- **適用角色**：第三方或內部應用開發者（`developer-web`）
- **前置條件**：開發者登入取得含 `developer_api` scope 之 Access Token
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `POST /api/v1/applications` | Developer API | Bearer JWT | 建立應用申請單，初始狀態為 `PendingReview`（並同步建 OAuth Client 標記 `pending_approval=true`） |
| 2 | `GET /api/v1/applications` / `GET /api/v1/applications/{applicationId}` | Developer API | Bearer JWT | 查詢名下應用列表與詳情，含目前審核狀態、審核意見（`reviewComment`）與有效永久授權會員數（`activeMemberCount`） |
| 3 | `PUT /api/v1/applications/{applicationId}` / `POST .../resubmit` | Developer API | Bearer JWT | **`PendingReview` 期間鎖定編輯（`409`）**；若遭管理員退件為 `Rejected`，可修改基本資料與 OAuth 設定後呼叫 `resubmit` 重新送審 |
| 4 | `PUT /api/v1/applications/{applicationId}/oauth-client` | Developer API | Bearer JWT | 設定 `clientType`（`Confidential` / `Public`）、`redirectUris` 與申請 `scopes`（由 `Confidential` 改 `Public` 會清除所有 Secret） |
| 5 | `PUT /api/v1/applications/{applicationId}/field-consents` | Developer API | Bearer JWT | 設定申請欄位、必要/選填與使用目的；`Active` 應用縮減（移除／必要改選填）立即生效（混合變更時亦同），擴張或改目的進待審 |
| 6 | `POST /api/v1/applications/{applicationId}/oauth-client/secrets` | Developer API | Bearer JWT | **僅限 `Active` 應用與 `Confidential` Client**；明文 Secret 僅回應一次；上限 2 把，發新金鑰時舊 `Active` 自動轉 `Expiring`（24h 寬限並存） |
| 7 | `DELETE /api/v1/applications/{applicationId}/oauth-client/secrets/{secretId}` | Developer API | Bearer JWT | 輪替完成後手動作廢舊金鑰，狀態轉為不可逆之 `Revoked` |
| 8 | `GET /api/v1/applications/{applicationId}/activity-logs` | Developer API | Bearer JWT | 分頁查詢該應用之公開憑據與設定變更歷史（含 `application.suspend`），不含明文密鑰、API Key 名稱、停用原因與管理員個資 |

---

#### 場景 7｜無固定 IP 伺服器對伺服器（S2S / M2M）雙模式驗證

- **適用角色**：企業後端排程、Webhook 接收端或內部微服務
- **前置條件**：應用專案已獲管理員核准為 `Active`
- **API 呼叫流程**：

| 模式 | 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|---|
| **模式 A：OAuth Client Credentials** | A1 | `POST /connect/token` | Auth Server | Client Secret | 傳入 `grant_type=client_credentials`，發行以 `sub = client_id` 識別之 M2M Access Token；禁止申請 `openid` 與 `offline_access` |
| **模式 B：HMAC-SHA256 API Key** | B1 | `POST /api/v1/applications/{applicationId}/api-keys` | Developer API | Bearer JWT | **僅限 `Active` 應用**發行；可選填 `expiresAt`，明文密鑰僅此次回應顯示 |
| **模式 B** | B2 | `GET /api/v1/applications/{applicationId}/api-keys` | Developer API | Bearer JWT | 檢視目前金鑰清單與狀態（`Active` / `Expired` / `Revoked`） |
| **模式 B** | B3 | `POST /api/v1/m2m/echo` | Developer API | HMAC Headers | 帶 `X-Api-Key`、`X-Timestamp`（容許 `±5 分鐘`）與 `X-Signature` 驗簽；須 Key 與所屬應用皆為 `Active` |
| **模式 B** | B4 | `DELETE /api/v1/applications/{applicationId}/api-keys/{keyId}` | Developer API | Bearer JWT | 單筆主動撤銷指定 API Key（不可逆） |

---

#### 場景 8｜平台管理員審核、一鍵緊急斷路器與不可篡改稽核查詢

- **適用角色**：平台管理員（`admin-web`，資料庫 `members.role` 為 `admin` 或已啟用二階段驗證的 `super_admin`）
- **前置條件**：透過 Dogfooding OAuth 取得同時含 `admin_api` scope 與 `role=admin`／`super_admin` 之 Access Token
- **API 呼叫流程**：

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `GET /api/v1/admin/applications` | Admin API | Bearer JWT（`admin_api` + `admin`／`super_admin`） | 篩選待審核（`PendingReview`）、營運中（`Active`）、退件或停用之全平台應用清單 |
| 2 | `GET /api/v1/admin/applications/{applicationId}` | Admin API | Bearer JWT（`admin_api` + `admin`／`super_admin`） | 檢視應用詳情、OAuth Client 設定、歷史審核紀錄與審核版本識別 `reviewVersion` |
| 3 | `PUT /api/v1/admin/applications/{applicationId}/status` | Admin API | Bearer JWT（`admin_api` + `admin`／`super_admin`） | **核准 (`Active`)** 寄核准信並寫 `application.approve`；**退件 (`Rejected`)** 必填 `reason` 寄退件信並寫 `application.reject`；`PendingReview` 核准／退件須帶 `reviewVersion`（未帶 `400`、不符回 `409 stale-review-version`），取消停用可省略（有帶仍比對），緊急停用忽略版本；**緊急斷路 (`Suspended`)** 鎖擁有者會員列與應用列後單交易整批作廢所有 API Key、OpenIddict Authorizations 與 Tokens；**復原 (`Active`)** 不復原舊憑證；核准與復原都要求擁有者 `Active`（否則 `409 owner-suspended`） |
| 4 | `PUT /api/v1/admin/applications/{applicationId}/field-changes/review` | Admin API | Bearer JWT（`admin_api` + `admin`／`super_admin`） | 審核已上線應用之待審欄位擴張／變更，必填 `reviewVersion`（未帶 `400`、不符回 `409 stale-review-version`）；核准取代生效設定，退件保留當下生效中設定（已移除的欄位不恢復）並記錄理由與稽核日誌 |
| 5 | `GET /api/v1/admin/audit-logs` | Admin API | Bearer JWT（`admin_api` + `admin`／`super_admin`） | 查詢含操作者 ID、動作、前後狀態、原因、作廢統計與真實 IP 之不可篡改稽核日誌（DB Trigger 阻擋修改刪除） |

---

#### 場景 9｜微服務健康檢查探測

- **適用對象**：Docker Compose Healthcheck、Kubernetes Probe 或負載平衡器
- **API 呼叫**：`GET /health`（免認證）於 3 個後端各自獨立提供 ASP.NET Core Health Checks 回應（`200 Healthy` / `503 Unhealthy`）。

---

#### 場景 10｜管理員指派與撤銷、超級管理員升降

以下端點僅限啟用中且已啟用二階段驗證的 `super_admin`。

| 步驟 | HTTP Method & Path | 所屬服務 | 認證方式 | 關鍵規則與安全重點 |
|---|---|---|---|---|
| 1 | `GET /api/v1/admin/administrators` | Identity API | Bearer JWT（`admin_api` + `super_admin` + `sid`） | 管理員清單；角色以資料庫現值為準 |
| 2 | `GET /api/v1/admin/administrators/candidates?email=` | Identity API | 同上 | 完整 Email 比對（不分大小寫） |
| 3 | `POST /api/v1/admin/administrators` | Identity API | 同上 | 重新輸入密碼；只能指派 `Active` 會員；寫 `admin.grant`、寄通知信 |
| 4 | `POST /api/v1/admin/administrators/revocations` | Identity API | 同上 | 不能撤銷自己；超級管理員須先降級；撤銷後對象的 Token 立即失效；寫 `admin.revoke`、寄通知信 |
| 5 | `POST /api/v1/admin/administrators/super-admins` | Identity API | 同上 | 只能升級啟用中的 `admin`；寫 `super_admin.grant`、寄通知信 |
| 6 | `POST /api/v1/admin/administrators/super-admins/revocations` | Identity API | 同上 | 不能降級自己；降為 `admin`；寫 `super_admin.revoke`、寄通知信 |

---

### 四、通用錯誤格式與 HTTP 狀態碼速查

所有非 2xx / 3xx 錯誤回應均遵守 **RFC 7807 Problem Details**（`Content-Type: application/problem+json`）：

| HTTP 狀態碼 | 常見成因與對應場景 |
|---|---|
| **`400 Bad Request`** | 欄位格式錯誤、OTP 錯滿 5 次（`sms-otp-max-attempts`）、OTP 逾期（`sms-otp-expired`）、Consent Ticket 過期或重複消費、管理員試圖設為 `PendingReview` |
| **`401 Unauthorized`** | 缺少、逾期或無效之 Cookie / RS256 Bearer JWT / OAuth Client Secret / HMAC 簽章與時間窗逾 `±5m` |
| **`403 Forbidden`** | 帳號為 `Suspended`（`member-suspended`）登入、Bearer Token 試圖呼叫 `FirstPartyCookie` 專屬高敏端點、非 `admin`／`super_admin` 呼叫 Admin API、超級管理員未啟用二階段驗證（`two-factor-required`）、密碼登入已停用（`password-login-disabled`） |
| **`404 Not Found`** | 應用、Secret、API Key 或會員紀錄不存在（或非本人所有） |
| **`409 Conflict`** | 完成註冊時 Email 已被非 Pending 帳號使用、Write-Once `birthday` 重寫衝突、`PendingReview` 期間編輯應用、`PendingReview` 直接停用、`Rejected` 遭管理員直接切換或未待審切換同狀態、審核版本識別過時（`stale-review-version`）、擁有者已停權（`owner-suspended`） |
| **`410 Gone`** | Email 驗證權杖（24h）或密碼重設權杖（15m）已逾效期 |
| **`429 Too Many Requests`** | 登入或重新輸入密碼的退避等待中（`retryAfterSeconds`）；忘記密碼或簡訊 OTP 觸發 **60 秒** 發送冷卻限制 |
