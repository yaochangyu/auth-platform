# 會員中心領域模型上下文 (Member Center Context)

會員中心領域負責管理平台自然人之會員身分識別、驗證憑據、註冊生命週期、認證會話 (Session) 以及第三方應用程式之授權存取。

## 統一領域語言 (Ubiquitous Language)

**Member (會員)**:
在平台上有一筆身分紀錄的自然人，以 Email 為全域唯一識別（不分大小寫）。自行註冊者須驗證 Email 才啟用；員工帳號由超級管理員建立（#127），建立當下即啟用、Email 尚未驗證。
_避免使用_: User (使用者), Account (帳號), Client (客戶端), Customer (顧客)

**Pending Member (待驗證會員)**:
`#117` 改為「先驗證 Email 再設密碼」前遺留之未驗證會員狀態；新註冊流程不再建立 `Pending` 會員，存量 `Pending` 會員可重新申請註冊或使用忘記密碼（#156 改寄註冊驗證信），於完成驗證後轉為 `Active`（#159：密碼來源為 LDAP 者除外）。
_避免使用_: UnverifiedUser (未驗證使用者), InactiveAccount (未啟用帳號)

**Member Status (會員狀態)**:
會員紀錄在系統中的生命週期階段（`Active` 已啟用、`Suspended` 停權，以及 `#117` 以前遺留的 `Pending` 待驗證）。
_避免使用_: AccountState (帳號狀態), UserStatus (使用者狀態)

以下標 #119 的詞彙為員工帳號整合設計（ADR-0017；#124 停權、#125 LDAP 登入、#126 LDAP 改密碼／到期／自助重設、#141 員工限制／驗證提示／2FA 導向、#127 建立員工帳號與作廢佔用 Email 與 #128 LDAP 重設密碼／停權同步／改員工 Email／定期比對皆已實作）。

**Member Suspension (會員停權，#119)**:
管理員對員工或一般會員的處分：擋下所有登入、撤銷 Session 與授權，並對其啟用中的應用專案觸發緊急斷路。復權不會自動恢復應用專案。不能直接停權管理員。
_避免使用_: Ban (封鎖), Disable (停用), Password Login Disabled (密碼登入停用)

**Authentication Source (密碼來源，#119)**:
每個會員固定的密碼驗證依據：`database` 或 `ldap`，建立後不可變更，沒有失敗後改驗另一來源的機制。
_避免使用_: Provider (提供者，指社群登入), Login Type (登入類型)

**Employee (員工，#119)**:
密碼來源為 LDAP、由超級管理員建立帳號的內部人員，角色為 `employee` 或 `admin`。不能用社群登入、不能自行改 Email。
_避免使用_: Staff (職員), Internal User (內部使用者), LDAP User (LDAP 使用者)

**Account Type (帳號類型，#119)**:
發給第三方的 `account_type` claim：`general` 或 `employee`，依密碼來源決定，與角色無關。
_避免使用_: Role (角色), User Type (使用者類型)

**Temporary Password (臨時密碼，#119)**:
超級管理員建立員工帳號或重設密碼時產生、只在畫面顯示一次的密碼，首次登入必須變更。
_避免使用_: Initial Password (初始密碼), Password Change Token (密碼變更票證)

**Email Voiding (Email 作廢，#119)**:
超級管理員把佔用公司 Email 的**未驗證**一般帳號的 Email 換成 `@void.invalid` 佔位值，以便建立員工帳號或修改員工 Email；帳號不停權、不刪除。
_避免使用_: Account Deletion (刪除帳號), Email Change (變更 Email；指一般會員本人操作，有別於 `super_admin` 修改員工 Email 的 `member.email_change` 稽核動作)

**Credential (認證憑據)**:
綁定於會員身上、用於驗證身分真偽的安全機密（如加鹽密碼雜湊）。
_避免使用_: Secret (機密), Key (金鑰), AuthData (驗證資料)

**Special Character (特殊符號)**:
密碼強度規則所認的特殊符號只有 32 個可見 ASCII 標點（U+0021–002F、003A–0040、005B–0060、007B–007E）；空白、中文、全形可用在密碼裡但不計入。對使用者顯示為「半形標點符號」。
_避免使用_: Symbol (符號), Non-alphanumeric (非英數字元)

**Registration Token (註冊驗證權杖)**:
儲存於 `registration_tokens` 的獨立單次有效權杖（效期 24 小時，逾期後保留 7 天才清除）；於先驗證 Email 再設密碼流程中核銷，核銷後才建立或啟用 `Active` 會員。與 `Verification Token`（綁定既有的 `MemberId`，供員工信箱驗證、重設密碼與變更 Email 使用）分離，避免未驗證註冊預先佔用會員資料。

**Verification Token (驗證權杖)**:
綁定既有 `MemberId` 的短效、單次使用加密權杖，用於員工信箱驗證、授權重設密碼或變更 Email（舊版一般註冊用 `EmailVerification` 權杖已停用）。
_避免使用_: OTP (動態密碼), Code (代碼), ActivationKey (啟用金鑰), AuthToken (認證權杖)

**Session Cookie (會話 Cookie)**:
作用域限定於 `.1111.com.tw` 的 HttpOnly 安全 Cookie，代表會員在瀏覽器中的有效登入會話。
_避免使用_: BearerToken (持有者權杖), JWT, AccessToken (存取權杖)

**Security Stamp (安全戳記)**:
儲存於會員紀錄上之唯一識別碼，每當密碼變更或重設時立即更新，用於使既有歷史 Session Cookie 瞬間作廢。
_避免使用_: Salt (鹽值), TokenVersion (權杖版本)

**Session (登入會話)**:
伺服器端記錄的一次有效登入，網頁以 Cookie 帶 SessionId、授權出去的 Token 以 `sid` claim 對應；可被單獨撤銷，滑動 14 天、絕對上限 30 天。第三方 Token 也綁定 Session（ADR-0018）：登出、切換帳號或 Session 過期即失效，第三方換票算活動；同一瀏覽器同時只登入一個帳號。
_避免使用_: Device (裝置，僅指其顯示資訊)

**LoginAttempt (登入紀錄)**:
一次成功或失敗的登入嘗試歷史，含時間、結果、方式、IP、地點與裝置資訊，保留 90 天；與 Session 為獨立概念。
_避免使用_: AuditLog (稽核紀錄)

**Second Factor (第二因子)**:
密碼之外的驗證方式，包含 Authenticator（TOTP）與 Email 驗證碼，另有一次性復原碼作為備援。
_避免使用_: MFA, OTP (動態密碼)

**Trusted Device (信任裝置)**:
通過第二因子後勾選信任、30 天內免再驗證的伺服器端記錄；改密碼、重設密碼、關閉 2FA、登出所有裝置時全部清除。

**Password History (密碼歷史)**:
會員先前用過的密碼雜湊（最多 3 筆），連同目前密碼用於禁止沿用。
_避免使用_: PasswordLog (密碼紀錄)

**Password Expiry (密碼到期)**:
密碼超過 180 天未變更的狀態；擋新的密碼登入、密碼登入 Session 的新 OAuth 授權與敏感操作，只能先變更密碼。社群登入與沒有密碼的會員不受限。
_避免使用_: Password Login Disabled (密碼登入停用，指猜測次數過多)

**Password Change Token (密碼變更票證)**:
到期密碼通過驗證後取得的短效、單次票證，只能用來設定新密碼。
_避免使用_: Session (登入會話)

**Login Backoff (登入退避)**:
同一帳號從同一來源 IP 連續驗證失敗後，下一次嘗試前必須等待的時間，越錯越久；只影響該來源，不影響其他來源的登入。
_避免使用_: Lockout (鎖定), Ban (封鎖), Rate Limiting (限流，指不分帳號的請求量限制)

**Password Login Disabled (密碼登入停用)**:
帳號跨來源累計 100 次驗證失敗後，密碼登入一律拒絕，直到重設密碼；社群登入不受影響。
_避免使用_: Lockout (鎖定), Suspended (停權是管理上的處分，兩者不混用)

**Login Backoff Policy (登入退避政策)**:
管理失敗計數、等待時間、停用門檻與歸零條件的領域規則。
_避免使用_: RateLimiter (限流器), BlockRule (封阻規則)

**Member Snapshot (會員快照)**:
授權中心為了簽發 Token、驗證同意與檢查 Session，從會員中心取得的唯讀、不可變會員資料。
_避免使用_: UserDto, MemberInfo, MemberRecord

**Outbox Message (發信交易任務)**:
在同一資料庫交易中持久化儲存、供背景背景服務非同步可靠派發的領域通知事件記錄。
_避免使用_: Job (工作), Task (任務), MailQueueItem (郵件佇列項目)

**Notification Mail (通知類信件)**:
不含會過期的驗證碼或一次性連結、晚到仍正確的信件（審核結果、停權／復權、帳號安全通知、「您已有帳號」、員工不開放自助重設的說明等）。判斷看內容，不看主旨。寄送失敗時重試約 24 小時。

**Time-Limited Mail (時效類信件)**:
含會過期的驗證碼或一次性連結的信件（註冊驗證、重設密碼、Email 驗證與變更確認、設定密碼、二階段與社群登入驗證碼）。最多嘗試 5 次；使用者可自行重新申請。

**Connected App (已連結的應用程式)**:
經由會員本人明確同意授權，得以代表該會員存取特定個人資源之第三方應用程式。
_避免使用_: Integration (整合), ThirdPartyClient (第三方客戶端), ExternalApp (外部應用程式)

**OAuth Client (授權客戶端)**:
在授權伺服器註冊且擁有唯一 Client ID，代表特定應用系統（Web SPA、原生 App 或後端服務）請求身分或資源存取授權之實體。
_避免使用_: Consumer (消費者), Caller (呼叫方), System (系統)

**Scope (存取範疇)**:
定義 OAuth Client 被允許代表會員讀取或操作之資源權限顆粒度（如 `openid`, `profile`, `email`）。
_避免使用_: Permission (權限), Role (角色), Privilege (特權)

**Consent (授權同意)**:
會員在授權伺服器呈現之介面上，針對 OAuth Client 所要求之 Scope 進行知情審閱並明確點選同意授權之動作與狀態。
_避免使用_: Approval (核准), Permit (許可), Allow (允許)

**Consent Ticket (授權同意票證)**:
由授權伺服器以 Brotli 壓縮後經安全加密簽章封裝的短效（如 5 分鐘）、單次使用的上下文憑證（`consent_id`），含簽發當下的核准欄位設定快照，安全地傳遞給前端以呈現同意畫面，確保畫面顯示與送出紀錄一致並防範重放與授權參數竄改。
_避免使用_: ConsentToken (同意權杖), RequestToken (請求權杖), FlowId (流程ID)


**Authorization Code (授權碼)**:
由授權伺服器發放之短效（如 1~5 分鐘）、單次使用且強制綁定 PKCE 查驗碼之臨時代碼，供客戶端後端安全換發權杖。
_避免使用_: AuthToken (認證權杖), GrantCode (許可碼), TemporaryKey (臨時金鑰)

**Access Token (存取權杖)**:
代表特定授權範圍且帶有數位簽章之短效憑證（JWT），客戶端以此向資源伺服器證明存取合法性。
_避免使用_: BearerKey (持有者金鑰), SessionToken (會話權杖)

**ID Token (身分權杖)**:
符合 OpenID Connect 規範之 JSON Web Token (JWT)，向客戶端證明當前已認證自然人會員的身分資訊（如 `sub`, `email`, `nickname` 等 Claims）。
_避免使用_: IdentityJwt (身分JWT), UserProfileToken (個人資料權杖)

**Refresh Token (重新整理權杖)**:
長效憑證，供受信任之客戶端在 Access Token 過期時向授權伺服器輪替換發新的 Access Token，而無需會員重複進行互動式登入。
_避免使用_: RenewToken (續約權杖), LongLivedToken (長效權杖)

**API Key (API 存取金鑰)**:
用於伺服器對伺服器（Server-to-Server, M2M）無人介入環境之高熵靜態憑證，具備環境前綴（`ak_live_` / `ak_test_`）並以單向雜湊安全存儲於資料庫。
發行時另附專供 HMAC 簽章使用的 API Secret（`as_…`）；API Key 只存單向雜湊，API Secret 因驗簽需要還原而以加密保存（見 ADR 0007）。
_避免使用_: AccessKey (存取金鑰), AppSecret (應用機密), TokenString (權杖字串)

**HMAC Request Signature (HMAC 請求簽章)**:
客戶端利用 API Secret 針對 HTTP 請求方法、路徑、時間戳記與 Body 內容進行 HMAC-SHA256 運算所得之防偽雜湊，用於在無固定 IP 環境下防止中間人竄改與重放攻擊（Replay Attack）。
_避免使用_: RequestHash (請求雜湊), Checksum (校驗碼), SignToken (簽章權杖)

**Client Credentials (客戶端憑據)**:
伺服器後端利用自身的 Client ID 與 Client Secret 直接向授權伺服器換發短效 Access Token 之無人介入身分憑據，用於機器間直接通訊。
_避免使用_: ServiceAccount (服務帳號), AppCredentials (應用憑據)

**Application (應用專案)**:
開發者在開發者後台建立、代表其產品的管理單位，含名稱、簡介、聯絡窗口與 Logo，並對應一個唯一的 `ClientId`；OAuth Client 與 API Key 都掛在它底下。
_避免使用_: Project (專案), Product (產品), Tenant (租戶)

**Application Status (應用專案狀態)**:
應用專案的審核與營運階段：`PendingReview` 待審核、`Active` 啟用中、`Rejected` 已退件（可修改後重新送審）、`Suspended` 已停用（由緊急斷路造成）。只有啟用中能發行憑證與取得授權。應用專案的 `Suspended` 一律稱「停用」，「停權」只用於會員。
_避免使用_: Approval Status (審核狀態), 停權 (指會員停權)

**Review Version (審核版本識別，`reviewVersion`，#203)**:
管理員檢視應用專案詳情時取得的待審內容 SHA-256 雜湊識別，用於核准、退件、取消停用與欄位變更審核時的樂觀鎖比對；與目前內容不符回 `409 stale-review-version`，緊急停用不檢查。
_避免使用_: 待審內容版本識別碼, 待審內容雜湊, 審核版本

**Application Ownership (應用程式擁有權)**:
每個應用專案恰由一位會員擁有，即建立它的開發者；OAuth Client 與 API Key 沒有自己的擁有者，隨所屬的應用專案。開發者只能看到與維護自己擁有的應用專案，管理員可審核與停用所有應用專案。擁有者停權時，其啟用中的應用專案連帶停用。
_避免使用_: TenantBinding (租戶綁定), AppUser (應用使用者)

**Developer (開發者)**:
在開發者後台建立並維護應用專案的會員。這是會員的一種身分用途，不是角色，不需另外申請或指派。
_避免使用_: Developer Role (開發者角色), Partner (合作夥伴)

**Developer Portal (開發者後台)**:
開發者建立應用專案、送審，以及管理 OAuth Client 與 API Key 的網站。
_避免使用_: 開發者中心, 開發者平台, 管理平台

**Admin Console (管理後台)**:
管理員審核與停用應用專案、處理會員停權，以及超級管理員管理管理員與員工帳號的網站。
_避免使用_: 管理平台, 後台 (未指明是哪一個)

**Audit Log (操作稽核日誌)**:
記錄管理員與開發者在管理後台與開發者後台中針對 Client 建立／設定異動（`application.oauth_config_update`）、Client Secret 發行與作廢（`application.secret_issue`、`application.secret_revoke`）、API Key 發行與撤銷（`application.api_key_issue`、`application.api_key_revoke`）、審核／停用／Token 撤銷、建立第一位超級管理員（`admin.bootstrap`）、管理員指派／撤銷（`admin.grant`、`admin.revoke`）與超級管理員升降（`super_admin.grant`、`super_admin.revoke`、升版時的 `super_admin.migrate`）等關鍵操作的不可變更軌跡記錄。
_避免使用_: History (歷史), OperationTrace (操作追蹤), EventHistory (事件歷史)

**Activity Log (變更歷史)**:
Audit Log 對開發者公開的子集：開發者後台中單一應用專案的 Client Secret、API Key、OAuth 設定變更與平台停用紀錄（依動作白名單過濾，不含停用原因與管理員個資）。
_避免使用_: ChangeHistory, OperationLog (操作紀錄)

**Administrator (平台管理員)**:
`members.role` 為 `admin` 的會員，可在管理後台審核所有應用專案並觸發斷路；不能指派或撤銷管理員。由超級管理員對啟用中的會員**指派**或**撤銷**（須重新輸入自己的密碼；不能撤銷自己；對象的所有登入立即失效並收到通知信）。auth-server 只在授權範疇含 `admin_api` 時，於換票當下讀取最新角色寫入 Access Token 的 `role` claim。另可停權與復權非管理員帳號（員工與一般會員，#119）。
_避免使用_: SuperUser (超級使用者), Root (根使用者), Operator (操作員)

**Super Administrator (超級管理員，#123)**:
`members.role` 為 `super_admin` 的會員：具備管理員的全部權限，另可指派／撤銷管理員、升級與降級超級管理員（不能降級自己；路徑 `member` ⇄ `admin` ⇄ `super_admin`，不可跳級）。密碼來源一律為資料庫，強制二階段驗證：未啟用任何第二因子前只能設定二階段驗證、改密碼、看個人資料與登出，且不能解除最後一種。系統至少保留一位啟用中的。沒有任何超級管理員時，部署者以啟動權杖於管理後台的初始設定頁建立第一位（新會員，或以現有密碼升級既有會員）。升版時既有 `admin` 全部升為超級管理員。建立員工帳號（#127）、重設 LDAP 密碼、改員工 Email（#128）已實作。
_避免使用_: SuperUser (超級使用者), Root (根使用者，亦勿與 LDAP rootdn 混用)

**Setup Token (啟動權杖)**:
沒有任何超級管理員時，identity-api 每次啟動產生並印在日誌的一次性權杖，只存記憶體，第一位超級管理員建立後失效。
_避免使用_: AdminKey (管理員金鑰), InitPassword (初始密碼)

**Circuit Breaker (緊急斷路)**:
應用專案被停用（`Suspended`）時，不論由管理員直接停用或因擁有者停權而連帶停用，即時作廢它所有的授權、Token 與 API Key，並讓它的 OAuth Client 拒絕一切新的請求。取消停用只解除 Client 的停用標記，已作廢的授權、Token 與 API Key 不會復原。
_避免使用_: Kill Switch (終止開關), Ban (封鎖), Disable (停用開關；「停用」是斷路後的應用專案狀態，不是這個機制的名稱)

**Public Client (公用客戶端)**:
運作於無法安全隱藏或存放 Client Secret 之終端環境（如 iOS/Android 原生 App 或瀏覽器純 SPA）的客戶端應用。在授權中心禁止核發 Secret，強制採用 PKCE (S256) 與 Universal Links 防護。
_避免使用_: NativeAppClient (原生客戶端), UntrustedClient (非信任客戶端)

**First-Party Client (第一方客戶端)**:
由平台官方直接維運之高信任應用（如 `member-web`、官方 App、官方行銷活動平台），具備存取內部擴充屬性與執行特定資料增量補填之權限。
_避免使用_: InternalClient (內部客戶端), SystemApp (系統應用)

**Attribute Completion (屬性補填)**:
針對未填寫之會員個人擴充欄位進行增量補充寫入的機制。依欄位屬性套用「欄位可變性策略（Field Mutability Policies）」：常態資料（如學歷、地址）允許隨時自由覆寫更新；防弊特徵資料（如生日）則採 Write-Once（填寫後即鎖定）原則，防止任意竄改以防範活動防弊漏洞。
_避免使用_: ProfileOverride (覆蓋檔案), DataSync (資料同步), ForceUpdate (強制更新)

**Dual-Scheme Authentication (雙軌鑑權)**:
在同一 API 服務中並存兩種身分認證方案（Web 端走 Session Cookie，行動端與第三方走 Bearer JWT），依請求來源通道自動判定驗證機制。
_避免使用_: MixedAuth (混合驗證), HybridLogin (混合登入)

**Token Revocation (權杖撤銷)**:
客戶端或授權中心依據 RFC 7009 主動向授權伺服器發出通知，立即使指定之 Refresh Token 失效並連帶終止其換票能力的安全生命週期動作。
_避免使用_: TokenDelete (權杖刪除), ExpireToken (過期權杖)

**External Identity (外部身分)**:
會員在某個社群登入提供者（Google、Microsoft、LINE、Apple、Facebook…）上的（提供者, `sub`）識別；身分以它為準，不以 Email 為準。解除綁定採軟刪除，已解除的社群帳號不會被自動綁回。
_避免使用_: SocialAccount (社群帳號), OAuthLink (OAuth 連結), FederatedUser (聯合使用者)

**Social Login (社群登入)**:
會員以外部身分提供者驗證後登入會員中心。只有提供者與本站的 Email 都已驗證才會自動綁定同 Email 會員；仍須通過會員自己的二階段驗證。
_避免使用_: SSO (單一登入), ThirdPartyLogin (第三方登入)

**Passwordless Member (無密碼會員)**:
以社群登入建立、尚未設定密碼的會員。需要目前密碼的敏感操作回 `password-not-set`，須先以 Email 驗證碼設定密碼。
_避免使用_: SocialUser (社群使用者)

