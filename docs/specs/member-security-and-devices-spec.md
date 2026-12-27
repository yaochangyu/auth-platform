# 功能規格書：會員中心安全設定與裝置管理

> 登入鎖定（5 次、15 分鐘、423）已由 [`login-backoff.md`](login-backoff.md) 與 [ADR-0015](../adr/0015-login-backoff-replaces-lockout.md) 取代。

## Problem Statement

會員無法自行強化帳號安全，也看不到帳號的登入狀況：不能編輯 Email／手機、沒有第二因子保護、不知道誰在何時何地登入過，發現可疑裝置時也無法單獨登出，只能整批作廢。

## Solution

在會員中心新增三組功能：

1. 編輯會員資料（含 Email、手機）。
2. 自選啟用的二階段驗證（Authenticator TOTP 與 Email OTP），含復原碼與信任裝置。
3. 登入紀錄（含地理位置）、登入中裝置清單（可單獨登出），以及登出所有裝置。

伺服器端以 Session（現況）與 LoginAttempt（歷史）兩個領域概念支撐，決策見 ADR 0012。

## User Stories

### 編輯會員資料
1. As a 會員, I want 編輯顯示名稱, so that 我的帳號呈現我想要的名稱。
2. As a 會員, I want 變更 Email, so that 帳號通知與驗證信寄到我現在使用的信箱。
3. As a 會員, I want 變更 Email 時必須輸入目前密碼並驗證新信箱, so that 他人借用已登入的瀏覽器也無法把帳號轉走。
4. As a 會員, I want 新 Email 在驗證通過前不生效, so that 打錯信箱不會讓我失去帳號。
5. As a 會員, I want 變更手機號碼時同樣需要密碼與簡訊驗證, so that 手機憑據與 Email 一樣安全。
6. As a 會員, I want 變更成功時舊 Email 收到通知, so that 帳號被入侵時我能察覺。

### 二階段驗證
7. As a 會員, I want 在安全設定自選啟用 2FA, so that 我能依需求提高保護而不被強迫。
8. As a 會員, I want 用 Authenticator App 綁定 TOTP, so that 登入時不依賴信箱。
9. As a 會員, I want 用 Email OTP 當第二因子, so that 沒有 Authenticator 也能啟用 2FA。
10. As a 會員, I want TOTP 與 Email OTP 可同時綁定, so that 一個失效時還有另一個可用。
11. As a 會員, I want 同時啟用兩者時預設輸入 TOTP 並可切換為 Email 驗證碼, so that 日常登入快速且臨時也有備案。
12. As a 會員, I want 啟用 2FA 時取得一組一次性復原碼且只顯示一次, so that 遺失第二因子時仍能進入帳號。
13. As a 會員, I want 用過的復原碼立即作廢, so that 復原碼外洩的風險降到最低。
14. As a 會員, I want 啟用或關閉 2FA 前重新輸入密碼, so that 他人無法趁我離座時更動我的保護設定。
15. As a 會員, I want 關閉 2FA 時還要通過第二因子, so that 只知道密碼的人無法拿掉保護。
16. As a 會員, I want 通過 2FA 後可勾選「信任此裝置 30 天」, so that 常用裝置不必每次輸入驗證碼。
17. As a 會員, I want 改密碼、重設密碼、關閉 2FA、登出所有裝置時清除所有信任裝置, so that 帳號出事後舊的信任不再有效。
18. As a 會員, I want 驗證碼連錯 5 次後暫時鎖定, so that 他人無法暴力猜測。
19. As a 會員, I want Email 驗證碼每分鐘最多寄 1 封且 10 分鐘過期, so that 我的信箱不被洗版、驗證碼不會長期有效。
20. As a 會員, I want 第三方應用程式的 OAuth 授權登入也要通過 2FA, so that 保護不會被授權流程繞過。
21. As a 會員, I want 啟用或關閉 2FA 時收到 Email 通知, so that 非我本人的變更能被發現。

### 登入紀錄與地理位置
22. As a 會員, I want 查看近 90 天登入紀錄, so that 我知道帳號最近的使用狀況。
23. As a 會員, I want 每筆紀錄顯示時間、成功或失敗、登入方式, so that 我能分辨正常與可疑嘗試。
24. As a 會員, I want 每筆紀錄顯示完整 IP, so that 我能比對自己的網路來源。
25. As a 會員, I want 每筆紀錄顯示國家與城市, so that 我一眼看出陌生地點。
26. As a 會員, I want 每筆紀錄顯示裝置與瀏覽器, so that 我能辨識是哪台裝置。
27. As a 會員, I want 失敗的登入嘗試也被記錄, so that 我能發現有人試圖闖入。
28. As a 會員, I want 從近 90 天未出現過的國家或裝置登入時收到 Email, so that 帳號被盜時能盡快反應。
29. As a 會員, I want 即使系統查不到地點，登入仍正常且地點顯示「未知」, so that 地理資料問題不會讓我無法登入。
30. As a 會員, I want 超過 90 天的紀錄自動清除, so that 我的個資不被無限期保存。
31. As a 會員, I want 登入紀錄只有我本人看得到, so that 我的 IP 與位置不外洩。

### 登入中裝置與登出
32. As a 會員, I want 看到目前登入中的裝置（網頁與行動端）, so that 我知道哪些地方還保持登入。
33. As a 會員, I want 每台裝置顯示最後活動時間、地點與裝置資訊, so that 我能判斷是否為自己的裝置。
34. As a 會員, I want 標示哪一台是目前這台, so that 我不會誤登出自己。
35. As a 會員, I want 單獨登出某一台裝置, so that 處理可疑裝置時不影響其他裝置。
36. As a 會員, I want 被登出的網頁或行動端下一次請求立即被拒絕, so that 撤銷真的馬上生效。
37. As a 會員, I want 登出所有裝置時保留目前這台, so that 我操作完不必重新登入。
38. As a 會員, I want 登出所有裝置前重新輸入密碼, so that 他人無法在我的瀏覽器上代為操作。
39. As a 會員, I want 登出所有裝置時一併撤銷第三方應用程式的 OAuth token, so that 已授權的應用程式也不能再存取我的帳號。
40. As a 會員, I want 登出所有裝置後收到 Email 通知, so that 非我本人的操作能被發現。
41. As a 會員, I want 改密碼後其他裝置（含行動端）的 Session 立即失效而目前這台保持登入, so that 被盜用的登入無法延續且我不必重新登入。
42. As a 會員, I want 重設密碼後所有 Session（含目前這台與行動端）立即失效, so that 忘記密碼的情境下任何殘留登入都被清除。
43. As a 會員, I want 已啟用 2FA 時變更 Email 也要通過第二因子, so that 他人無法靠密碼把 Email OTP 轉到自己的信箱。
44. As a 會員, I want 以密碼登入成功但尚未通過第二步時不會取得任何登入狀態, so that 2FA 不會被繞過。
45. As a 會員, I want 被撤銷 Session 的瀏覽器無法再取得 OAuth 授權碼, so that 單獨登出對授權流程同樣立即生效。
46. As a 會員, I want Session 閒置 14 天後過期且最長 30 天必須重新登入, so that 遺忘的登入不會永久有效。

## Implementation Decisions

- **範圍與 ADR**：2FA 由原排除範圍移入；Session 管理採 ADR 0012，ADR 0002 的「登出所有裝置」部分由其取代。
- **Session（領域概念）**：新增伺服器端 Session，網頁 Cookie 帶 SessionId、行動端 JWT 帶 `sid` claim；每次請求直接查資料庫確認未撤銷，不加快取；滑動 14 天、絕對上限 30 天；記錄最後活動時間。
- **LoginAttempt（領域概念）**：成功與失敗皆記；內容含時間、結果、登入方式、完整 IP、國家與城市、解析後的裝置與瀏覽器；保留 90 天，由背景作業清除。與 Session 為獨立兩個概念，登入成功時兩邊各寫一筆並關聯。
- **撤銷職責切分**：單機登出與登出所有裝置只撤銷 Session（登出所有裝置保留目前這台）；改密碼輪替 Security Stamp 並撤銷其他 Session、保留目前這台；重設密碼輪替 Security Stamp 並撤銷全部 Session；登出裝置不動 Security Stamp；停權、角色異動、員工帳號的密碼與 Email 異動等帳號管理流程也會輪替。改密碼、重設密碼、關閉 2FA、登出所有裝置皆清除信任裝置記錄。
- **第一方 token 的 Session 綁定**：第一方（免同意）Client 的 `sid` 沿用授權當下 Cookie 內的 Session 識別碼（auth-server 不建立 Session），放進 Access Token 並內部保存於 Authorization Code 與 Refresh Token；換 token、refresh 與 member-api 驗證 Bearer 時都檢查 Session 未撤銷、未過期，Session 絕對上限 30 天優先於 Refresh Token 效期。App 與瀏覽器共用 Cookie 時是同一個 Session（建議 App 用 ephemeral 登入以各自獨立）。第三方 Token 同樣帶 `sid` 並受檢查（ADR-0018）；沒有 `sid` 的 Authorization Code 與 Refresh Token 一律拒絕；UserInfo 檢查 Session（沒有 `sid` 的舊 Access Token 放行到到期）。
- **Session 擁有者**：Session 資料由 member-api 擁有；auth-server 的 Cookie 驗證與授權端點透過唯讀接縫查詢 Session，已撤銷即拒絕發授權碼。
- **auth-server 的 Session 檢查**：授權、同意與 UserInfo 端點只檢查 Session；授權請求（Cookie 驗證）與 Refresh Token 換票視為 Session 活動，節流更新最後活動時間，因此只用第三方應用、不進會員中心的使用者，Session 可超過 14 天，仍以 30 天為上限。第一方 Client 的 Token 綁定 Session 由 #69 處理（見上一條）。
- **第三方 token 撤銷**：登出所有裝置、改密碼、重設密碼依會員撤銷 OAuth token；登出、單一裝置登出、切換帳號只讓該 Session 授權的 token 失效（ADR-0018）；已發出的 Access Token 對只驗 JWT 的資源伺服器仍有效至自然到期（15 分鐘加 `ClockSkew`）。第三方換票算 Session 活動。
- **最後活動時間**：加上節流（距上次更新達 5 分鐘才寫入），避免每次請求都寫資料庫。
- **Cookie 與 Session 期限**：會員 Cookie 與 Session 滑動期限一致（14 天），避免清單出現已失效的幽靈 Session。Cookie 到期時間為「最後活動時間 + 14 天」，在最後活動時間更新，或 Cookie 簽發已滿節流間隔時重發；30 天絕對上限只由伺服器端判定，Cookie 不另外截短。
- **裝置管理入口**：裝置清單、單機登出、登出所有裝置僅限會員中心網頁（第一方 Cookie）操作；清單內容含網頁與行動端 Session。
- **2FA 模型**：自選啟用；TOTP 與 Email OTP 可並存，預設 TOTP；一次性復原碼；信任裝置 30 天；適用會員登入含 OAuth 授權流程，密碼驗證通過後不發登入狀態，只發短效、單次使用、綁定會員與回跳目標的待驗證票證，第二步通過才建立 Session。2FA 失敗計數以會員為單位，不因重新輸入密碼而歸零；與密碼共用既有鎖定政策與鎖定時間，復原碼輸入錯誤與關閉 2FA 時的第二因子錯誤都計入。
- **機密儲存**：TOTP 密鑰以 Data Protection 加密；復原碼與 Email 驗證碼只存雜湊，用過即作廢。
- **信任裝置**：存於伺服器端（只存雜湊），搭配獨立長效 Cookie；效期 30 天，可被伺服器端清除。
- **TOTP 細節**：綁定時須先輸入一組正確驗證碼才算啟用；同一時間區間的驗證碼不可重複使用；容許固定的時間誤差。
- **Email OTP 與復原碼**：Email OTP 限流以會員為單位，新碼作廢舊碼；復原碼重新產生需重新輸入密碼，使用後通知會員。
- **啟用 2FA 時**：既有 Session 不撤銷。
- **風險揭露**：只綁 Email OTP 時，信箱被盜仍可同時通過密碼重設與第二因子，介面需揭露此風險。
- **OTP 防濫用**：連錯 5 次暫時鎖定；Email OTP 每分鐘最多 1 封；驗證碼 10 分鐘過期。
- **需重新輸入密碼的操作**：啟用 2FA、關閉 2FA（另需第二因子）、重新產生復原碼、登出所有裝置、變更 Email 或手機。
- **憑據變更**：新 Email 或手機須通過驗證才生效；成功後通知舊 Email。已啟用 2FA 時變更 Email 另須通過第二因子。既有手機綁定流程改為須重新輸入密碼、限第一方 Cookie，第三方 token 不可呼叫，且不可在無密碼下覆寫既有手機。
- **IP 來源**：以設定的可信反向代理解析出的來源 IP 為準（比照 admin-api 的可信代理做法），登入紀錄、新位置判斷與既有限流一併改用，不信任客戶端自行帶入的轉送標頭。
- **GeoIP**：使用本機 MaxMind GeoLite2 資料庫查詢，資料庫檔不納入版本控管，路徑由設定指定；檔案缺失時地點為「未知」且不影響登入；更新步驟記錄於文件。以「GeoIP 查詢」為單一可抽換接縫。
- **新位置判斷**：以近 90 天**成功**登入紀錄比對，國家或裝置未曾出現即視為新位置；地點為「未知」不觸發通知；裝置以解析後的類型與作業系統比對，避免瀏覽器版本更新造成誤報。
- **新位置判斷細節（#70）**：基準為近 90 天成功登入（不含本次）；沒有基準（第一次登入、90 天內無成功登入）不通知；本次裝置無法辨識時只以國家判斷；基準中的未知國家與未知裝置不放進「已出現」集合，但該筆仍算有基準；國家與裝置（類型、作業系統）分開比對。通知信為純文字，含台北時間、地點、裝置、完整 IP（寄給本人）與處理建議，地點字串去除角括號；並行的新位置登入可能各寄一封。
- **編輯與變更 Email 細節（#71）**：顯示名稱沿用 PATCH 個人檔案（第一方 Cookie 或第一方 Client 具 profile 範疇的 Bearer，第三方 Token 一律 403），去除前後空白後 1–50 字。變更 Email：申請（第一方、重新輸入密碼，60 秒冷卻）→ 確認信寄新 Email（24 小時、單次、重新申請作廢舊的）→ 確認端點匿名（權杖即憑證）；新 Email 已被任何狀態會員使用回明確 409，申請與確認各檢查一次並以唯一索引保底；成功後不撤銷 Session，通知信寄舊 Email（新 Email 遮罩）並作廢該會員未使用的重設密碼權杖；改密碼、重設密碼、登出所有裝置會作廢待確認的變更。申請端點輸錯密碼已納入 `PasswordReentryGuard` 鎖定防護；註冊與變更 Email 的唯一性不分大小寫（全域唯一 `lower(email)`，#125），登入比對仍區分大小寫。
- **手機綁定與變更（#72）**：新增 PUT /api/v1/member/phone（第一方 Cookie；密碼＋新手機簡訊驗證碼），驗證順序為密碼→狀態→相同手機→驗證碼→衝突；只收 09 開頭 10 碼；已驗證的同一支號碼回 phone-unchanged，註冊時填寫但未驗證者允許補驗證；成功只通知會員 Email（手機遮罩）、不通知舊手機、不撤銷 Session。verify-phone 改為只校驗驗證碼、不寫入會員。已知不處理（另開工單）：註冊端點可匿名枚舉手機是否已綁定且 Pending 會員重新註冊可不驗密碼覆寫手機、send-sms-otp 匿名且允許任意國碼（SMS pumping 風險）、輸錯密碼不計入鎖定。
- **TOTP 與復原碼實作細節（#73）**：端點為 GET two-factor、POST totp/setup、totp/enable、recovery-codes、disable（全限第一方 Cookie）。setup 需密碼並取代未啟用的舊密鑰；待啟用密鑰 10 分鐘內有效、最多 5 次錯誤驗證碼（不計入帳號鎖定）；啟用不撤銷 Session。關閉與重新產生復原碼都需密碼＋第二因子（TOTP 或復原碼），判斷順序為鎖定→密碼→已啟用→第二因子，第二因子錯誤與密碼登入共用計數與鎖定政策，成功後歸零。TOTP 為 RFC 6238（SHA1、30 秒、6 位、前後各 1 區間），記錄比對到的區間並只接受更大的區間，並行以條件式更新保證單次使用。密鑰以 Data Protection（目的字串 MemberApi.TwoFactor.TotpSecret.v1）加密；復原碼 10 組 Crockford Base32 分 5-5，以會員 ID 加鹽的 SHA256 儲存，輸入不分大小寫、可省略連字號、容許前後空白。正式環境須設定 Auth:DataProtectionKeyDirectory 持久化金鑰，否則重啟後密鑰無法解密。已知不處理：輸錯密碼不計入鎖定、關閉 2FA 時清除信任裝置（#76）、復原碼使用後作廢的行為於 #74 驗證、Email OTP 風險揭露於 #75。
- **登入 2FA 挑戰實作細節（#74）**：已啟用 2FA 的會員密碼正確時，第一步回 202 與待驗證票證（32 byte 隨機、只存雜湊、5 分鐘、單次、Payload 綁定 returnUrl；同一會員同時只有一張有效票證，新票證發出時舊票證作廢；關閉 2FA 時一併作廢），不建立 Session、不歸零失敗計數、不寫登入紀錄。第二步（`POST /api/v1/auth/login/two-factor`，套用 Login 限流）判斷順序：票證有效（不存在、非登入用途、已逾時、已使用、會員非 Active、已不再啟用 2FA 皆回 401）→ 鎖定（423）→ 第二因子（錯誤回 400，票證不作廢，與密碼共用失敗計數）。成功才建立 Session、失敗計數歸零、寫登入方式為 two-factor 的成功紀錄（新位置通知此時才判斷），票證以條件式更新作廢；用復原碼成功另寄「已使用復原碼登入」通知。已知取捨：票證不綁 IP 或裝置（取得票證仍須第二因子）；OAuth 授權流程銜接留給 #77，信任裝置免第二因子留給 #76。
- **Email 驗證碼實作細節（#75）**：每位會員單一驗證碼資料列（新碼覆蓋舊碼＝作廢舊碼；SentAt 作每分鐘 1 封限制，登入寄碼與管理寄碼共用；10 分鐘；只存加入會員 ID 的 SHA256 雜湊；條件式更新單次使用）。端點：`POST /member/two-factor/email-otp/send`（密碼＋purpose=enable|verify）、`…/email-otp/enable`、`…/email-otp/disable`；登入第二步 `POST /auth/login/two-factor/email-otp` 寄碼（票證有效、未鎖定、已綁定才寄；不消耗票證、不計失敗）後以 `emailCode` 完成登入。綁定時錯誤 5 次作廢該碼且不計鎖定；登入、解除、重新產生復原碼時錯誤與 TOTP、復原碼共用失敗計數與鎖定。復原碼屬於整個 2FA：第一種因子啟用時發 10 組，之後再綁另一種不再發，最後一種解除才刪除復原碼並作廢登入票證；解除任一種都可用任何已啟用的因子驗證。登入挑戰回應 `methods` 與 `defaultMethod`（有 Authenticator 預設 totp，否則 email-otp）。狀態回應 `emailOtpOnly` 供介面揭露「只綁 Email 驗證碼時，信箱被盜可同時通過密碼重設與第二因子」。
- **信任裝置實作細節（#76）**：第二步 `trustDevice=true` 且成功時才建立記錄（32 byte 隨機權杖，只存 SHA256 雜湊，唯一索引）與 `trusted_device` Cookie（HttpOnly、SameSite=Lax、Path=/api/v1/auth、不設 Domain、Secure 依設定、固定 30 天不續期）。第一步密碼正確且 Cookie 有效（屬於該會員、未過期、未清除）才略過第二因子，失敗計數歸零、登入紀錄方式為 trusted-device；Cookie 無效時一律照常挑戰。鎖定、密碼錯誤、停權的判斷都在信任判斷之前。清除時機：改密碼、重設密碼、登出所有裝置（連目前這台一起清）、最後一種第二因子解除（2FA 完全關閉）；只解除其中一種、另一種仍在時不清除；鎖定與 Email／手機變更不清除。已知取捨：不綁 IP 或裝置、不主動清理過期記錄、不提供單一信任裝置的列出與撤銷、同一瀏覽器多帳號共用一個 Cookie 名稱（後者覆蓋前者）、2FA 完全關閉與並行的第二步勾選信任之間有極小競態。OAuth 授權流程走同一條登入路徑（member-web 同源呼叫 member-api），Cookie 自然適用。
- **OAuth 授權流程的 2FA（#77）**：不需要另一套機制。auth-server 無登入端點（未登入只 302 到會員登入頁並帶授權網址為 returnUrl），而發出 Session Cookie 的路徑只有 member-api 的登入第一步（無 2FA 或帶有效信任 Cookie 時）與登入第二步，所以授權流程天然被 2FA 擋住。要維持的不變量：①授權網址作為 returnUrl 在兩步之間原樣保留；②非 1111.com.tw 的 returnUrl 在第一步就被拒絕；③信任裝置 Cookie 在授權流程同樣有效。日後若新增任何其他發 Session 的路徑，必須同樣通過 2FA 判斷。
- **變更 Email 的第二因子（#78）**：`POST /member/email-change` 在已啟用 2FA 時須帶 code／recoveryCode／emailCode 擇一；驗證在改信箱之前，Email 驗證碼寄到目前信箱（所以僅憑密碼無法把驗證碼轉到他人信箱）。缺少第二因子回 400 不計失敗；第二因子錯誤與登入密碼錯誤、關閉 2FA 共用失敗計數與鎖定。確認步驟（權杖寄到新信箱）不重驗第二因子，成功時一併作廢未使用的 Email 二階段驗證碼（因子本身保留）。未啟用 2FA 的流程不變。啟用任一種第二因子時，尚未確認的 Email 變更權杖一併作廢（避免在啟用 2FA 前申請、啟用後再確認而繞過）；不消耗第二因子的檢查（狀態、新舊相同、60 秒冷卻）排在第二因子之前，Email 已被使用（409）排在之後；鎖定中即使沒帶第二因子也回 423；申請成功清除失敗計數。已知取捨：Email 驗證碼綁定的是會員而非信箱，改信箱後後續驗證碼寄到新信箱。
- **過期資料清除（#83）**：背景服務（`ExpiredRecordPurgeWorker`，設定 `Purge:ExpiredRecordsEnabled` 預設開）每小時刪除 `ExpiresAt` 已過的信任裝置與 Email 二階段驗證碼；只刪已過期的列，有效期內的（含已使用但未過期的驗證碼，其 SentAt 仍用於 1 分鐘發送間隔）一律保留。簡訊驗證碼（SmsOtps）保留 2 天（每日發送額度的視窗是 24 小時）後一併清除（#87）。
- **鎖定判斷原子化（#85）**：登入與重新輸入密碼的「鎖定判斷＋比對密碼＋失敗計數」在同一個列鎖（`FOR UPDATE`）交易內完成，同一會員的並行嘗試排隊；讀到鎖定就不比對密碼。因此並行送出 10 次錯誤密碼，只有前 5 次會比對（4 次 401、第 5 次起 423），不會超過鎖定門檻的猜測次數。第二因子錯誤的計數仍沿用原本的做法。
- **手機只有已驗證才獨占（#86）**：資料庫改為過濾唯一索引（`phone_verified_at IS NOT NULL`）；`FindByPhoneAsync` 只認已驗證的手機（登入、衝突判斷皆同），註冊時填寫的未驗證號碼不擋他人、不能拿來登入；某會員驗證綁定後，其他會員上未驗證的同號碼清為空。
- **第二因子失敗計數原子化（#89）**：登入第二步與敏感操作的第二因子驗證，鎖定判斷、驗證（含消耗驗證碼）、計數在同一把列鎖內完成，並行猜測不會超過 5 次。
- **已連結應用程式與 OpenIddict 同步（#91）**：清單與撤銷直接讀寫 auth-server 的 OpenIddict 授權（同一資料庫），不再使用 member-api 自己的 `member_grants`／`connected_apps`（已由 migration 移除，原本沒有任何流程會寫入）；撤銷時授權與其底下 Token 一併失效。
- **通知**：啟用／關閉 2FA、登出所有裝置、變更憑據、新位置登入皆寄 Email，經 Transactional Outbox（ADR 0003）。
- **API 契約**：遵循 API First，先更新 member-api 與 auth-server 的 OpenAPI，再實作；新增能力含資料編輯、2FA 管理與驗證、登入紀錄查詢、Session 清單與撤銷、登出所有裝置。
- **前端**：會員中心新增安全設定相關畫面；狀態與副作用抽到 Composables，View 維持薄視圖。
- **隱私**：登入紀錄含完整 IP，屬個資，僅限會員本人存取。

## Testing Decisions

- **好測試的標準**：只驗證外部可觀察行為（HTTP 回應、資料庫最終狀態、寄出的信），不測內部實作細節。
- **接縫**：以最高層的 HTTP API 為單一主要接縫，採 BDD + WebApplicationFactory + Testcontainers（真實 PostgreSQL），遵循 ADR 0001。唯一新增的可抽換接縫是「GeoIP 查詢」，測試中以固定結果取代，避免依賴真實 mmdb；Email 以既有的 Outbox／測試郵件機制驗證。
- **涵蓋範圍**：上述 User Stories 皆以 Given-When-Then 情境驗收，重點包含撤銷即時生效、行動端 `sid` 撤銷、鎖定與限流、保留期限清除、新位置通知判斷。
- **前置依據**：沿用現有會員中心 BDD 情境的寫法與測試基礎設施。
- **前端**：沿用會員中心既有的組件與 Composable 整合測試做法。
- **機密儲存斷言**：以「資料庫內不是明文」驗證 TOTP 密鑰與復原碼。
- **強制審核點**：BDD 情境編寫完成後，必須先交由使用者審核，通過後才開始實作。

## Out of Scope

- WebAuthn / Passkey，以及簡訊 OTP 作為第二因子。
- 管理員與開發者入口的 2FA（本次僅會員登入含 OAuth 授權流程）。
- 強制 2FA，或依角色、風險決定是否要求 2FA。
- GeoLite2 資料庫自動更新排程。
- Session 查詢快取（待實測有瓶頸再評估）。
- 登入紀錄匯出、管理員查看他人登入紀錄。

## Further Notes

- 受 ADR 0001、0003、0012 約束；會員中心主規格的排除項已同步調整。
- 依專案規範本應發 GitHub Issue，本次依使用者指示僅保留本機存檔，**不發 Issue**。
- 隱私：完整 IP 與城市屬個資；應用程式日誌不得重複記錄完整 IP，帳號刪除時一併清除登入紀錄。專案內目前沒有隱私政策文件，法規依據待確認。
- 新增 Session 與 2FA 狀態機，需依專案規範補入狀態機總覽並由腳本重新產出圖表。
- 待另行確認：已連結應用程式清單讀取的資料與 OAuth authorization 是否同步。
