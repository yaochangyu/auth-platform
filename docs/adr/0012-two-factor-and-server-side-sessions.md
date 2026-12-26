# 0012. 引入二階段驗證 (2FA) 與伺服器端 Session 資料表

- **狀態 (Status)**: 已採納 (accepted)；部分取代 ADR 0002 與 ADR 0008 §4 中「登出所有裝置」的機制
- **日期 (Date)**: 2026-12-13
- **修訂**: §4 的第三方 Token 規則由 [ADR-0018](./0018-bind-third-party-tokens-to-session.md) 取代（#119，#122 已實作）

## 背景脈絡 (Context)

`member-center-spec.md` 原將 MFA / TOTP 列為排除範圍，且 Session 為無狀態 Cookie，只靠 Security Stamp（ADR 0002）整批作廢。現需求新增：自選式二階段驗證（Authenticator + Email OTP）、登入紀錄含地理位置、列出登入中裝置並可單獨登出、登出所有裝置時保留目前這台。無狀態 Cookie 無法單獨撤銷某一台，也無法列出登入中裝置。

## 決策 (Decision)

1. **納入 2FA**：移除「多因素驗證」排除項，改為自選啟用的 TOTP 與 Email OTP，含一次性復原碼與 30 天信任裝置。適用會員登入含 OAuth 授權流程。
2. **新增 `sessions` 資料表**：Web Cookie 帶 SessionId，行動端 JWT 帶 `sid` claim；每次請求直接查資料庫驗證未撤銷（主鍵索引，不加快取）。滑動 14 天、絕對上限 30 天。
3. **新增 `login_attempts` 資料表**：成功與失敗都記，保留 90 天。
4. **職責切分**：
   - 登出所有裝置、單一裝置登出 → 撤銷 Session（登出所有裝置保留目前這台）。第三方 OAuth token 在登出所有裝置、改密碼、重設密碼時撤銷，單機登出不撤銷。
   - 改密碼 → 輪替 Security Stamp 並撤銷其他 Session，保留目前這台；重設密碼 → 輪替 Security Stamp 並撤銷全部 Session。
   - 第一方 token（網頁與行動 App，免同意 Client）綁定 Session：`sid` **沿用授權當下 Cookie 內的 Session 識別碼**，放進 Access Token，並隨 Authorization Code 與 Refresh Token 內部保存（ID Token 不含）；第三方 token 不帶 `sid`。不採「換 token 時另建 Session」，因為那會讓 auth-server 寫入 member-api 擁有的 Session，破壞唯讀接縫。取捨：App 若與瀏覽器共用 Cookie（非 ephemeral 登入），App 與該瀏覽器是同一個 Session，裝置清單只有一筆，登出其一會連帶影響另一個；建議 App 以 ephemeral 瀏覽器工作階段登入，即各自獨立。
   - 部署前核發、沒有 `sid` 的 Refresh Token 與第三方 token 無法區分，一律放行（不檢查 Session）；第一方舊 Refresh Token 最長 30 天自然淘汰。UserInfo 端點不檢查 Session，已撤銷 Session 的 Access Token 最長 15 分鐘仍可查 UserInfo（member-api 端則每次請求檢查）。
   - auth-server 透過唯讀接縫查詢 member-api 擁有的 Session，已撤銷即拒絕授權與換 token；member-api 驗證 Bearer 時，帶 `sid` 的 token 同樣每次查詢 Session。
5. **GeoIP**：本機 MaxMind GeoLite2 mmdb，不進 Git；檔案缺失時地點顯示「未知」且不影響登入。
6. **機密儲存**：TOTP 密鑰以 Data Protection 加密，復原碼只存雜湊。
7. **信任裝置**：存伺服器端（只存雜湊）搭配長效 Cookie，以便在登出所有裝置時清除。
8. **2FA 流程**：密碼通過後只發待驗證票證，第二步通過才建立 Session；失敗計數以會員為單位。
9. **IP 來源**：只信任設定的反向代理，比照 admin-api。

## 後果 (Consequences)

- **正面**：可單獨撤銷、可列出裝置、Web 與行動端行為一致。
- **與離線驗證的偏離**：ADR 0005、0008 §1 的第一方 Bearer 離線驗證，對 member-api 改為有狀態（查 Session）；其他資源伺服器維持離線驗證，已發出的 Access Token 最長 15 分鐘後才自然失效。
- **代價**：每次請求多一次 DB 查詢（待實測有瓶頸再加快取）；ADR 0002 的 Security Stamp 不再負責「登出所有裝置」；需維護 GeoLite2 檔案更新。
- **隱私**：登入紀錄含完整 IP，屬個資，90 天保留期限由背景作業清除。

> 補充：除改密碼與重設密碼外，停權、角色異動、員工帳號的密碼與 Email 異動（含 LDAP 端的同步）等帳號管理流程也會輪替 Security Stamp；登出所有裝置仍不輪替。

> 補充（#113）：ADR-0016 另將登入失敗與密碼異動（含完整 IP）永久寫入管理稽核紀錄；本 ADR 的登入紀錄期限與查詢範圍不變。
