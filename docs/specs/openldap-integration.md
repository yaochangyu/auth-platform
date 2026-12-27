# 功能規格書：整合 OpenLDAP（員工／管理員帳號）與 `super_admin` 角色（#119）

狀態：**已定案。拆單 1（#120）、拆單 3（#123）、#124（停權）、#125（LDAP 登入、Email 全域唯一與 OIDC `account_type`）、#126（LDAP 改密碼、到期與自助重設）、#141（`member-web` 員工限制、Email 驗證提示與 `two-factor-required` 導向）、#127（建立員工帳號與作廢佔用 Email）與 #128（LDAP 重設密碼、停權同步、改員工 Email 與定期比對）已實作**。決策見 [ADR-0017](../adr/0017-openldap-for-staff-accounts-and-super-admin.md)、[ADR-0018](../adr/0018-bind-third-party-tokens-to-session.md)（已接受）。
標「**預設**」者是未經詢問、本文自行填上的作法；標「**待驗證**」者尚未驗證。出處代號 `[S n]` 見 [§15](#15-出處)。

## 1. 範圍與已定案

依 [#119](https://github.com/yaochangyu/auth-platform/issues/119) 與 2026-12-24 的後續定案。後者與 #119 內文不同處以後者為準（#119 內文尚未更新）。

- 本平台自建 OpenLDAP（docker-compose，含資料 volume）。
- 密碼來源逐帳號指定（`members.auth_source`，LDAP 帳號另存 `entryUUID`）；**不做** LDAP 失敗改驗資料庫。
- LDAP **只給內部員工新建帳號**。不把任何既有帳號轉成 LDAP，也不做 LDAP 轉資料庫。
- 角色：`member`、`employee`（新增）、`admin`、`super_admin`（新增），存平台資料庫。
- `super_admin`：指派／撤銷管理員、新增與降級 `super_admin`（不可撤銷自己）、建立 LDAP 帳號、重設 LDAP 密碼；也可做 `admin` 的應用審核與稽核查詢；一律資料庫來源；強制 2FA。
- `admin` 與 `super_admin` 可停用非管理員（員工與一般會員）。**會員停權是新功能**。
- **Email 全域唯一**，一般帳號與員工帳號不共用。單一登入頁，由帳號本身的 `auth_source` 決定密碼來源。
- 公司 Email 已被一般帳號使用時：已驗證者由本人改 Email；未驗證者由 `super_admin` 作廢其 Email。
- 臨時密碼在畫面顯示一次；首次登入須改密碼。
- LDAP 保留 `pwdMaxAge`、寬限登入 0。到期者走重設密碼流程，**僅到期時**開放 Email 自助重設，其他忘記密碼由 `super_admin` 重設。
- LDAP 帳號不支援社群登入。
- 特殊符號統一為 ASCII 標點。
- LDAP 故障時回 503（接受外部可能藉此分辨）。
- `super_admin` 不能直接停用 `admin`／`super_admin`，須先撤銷或降級。
- 員工 Email 驗證前 `email_verified = false`，並加 `account_type` claim。
- 同一瀏覽器同時只登入一個帳號（登入另一個即登出前一個）。
- 已驗證手機號碼維持全域唯一（現行）。
- 員工不可自行改 Email，由 `super_admin` 修改。
- 停權帳號時連帶停用其開發者應用程式與 API Key（比照緊急斷路）。
- 第三方 Token 綁定會員 Session，登出或切換帳號即失效；適用所有帳號。
- Session 過期也讓第三方 Token 失效；第三方換票算 Session 活動。
- 升版前沒有 `sid` 的第三方 Refresh Token 一律拒絕，重新授權。
- Session Cookie 維持 14 天；Cookie 過期後切換帳號撤不到舊身分的第三方 Token，列為接受的限制。
- 員工 Email 尚未驗證時仍允許寄到期自助重設信；重設成功視為 Email 已驗證。
- 退避、稽核、Session、2FA 留在應用程式；`pwdLockout` 關閉。
- **預設**：LDAP 員工被指派為 `admin` 後撤銷時，回到 `employee`。

## 2. 架構

```
瀏覽器／App ──> identity-api ──LDAPS──> openldap（不對外開 port，volume：ldap-data、ldap-config）
                    │
                    └──> PostgreSQL（會員、角色、auth_source、Session、稽核）
admin-api ──> PostgreSQL（不連 LDAP）
developer-api（不使用 role、不驗密碼；應用與 API Key 會受會員停權影響，§5.8）
```

- **只有 identity-api 連 LDAP**。LDAP 帳號的建立、重設與所有帳號的停用 API 都放 identity-api（管理後台以 nginx 同源代理，比照 #111 的 `/api/v1/admin/administrators`）。
- **資料庫是帳號、角色、狀態的權威**；LDAP 只是密碼與密碼政策的儲存處。
- 既有 Session、授權碼、Refresh Token 流程不讀 LDAP；LDAP 故障不影響已登入者。

### 2.1 部署

| 項目 | 作法 |
|---|---|
| 映像 | 自建（`tools/openldap/`）：Debian trixie 的 `slapd` ＋ `slapd-contrib`。trixie 的 `slapd-contrib` 含 `ppm.so`[S8]；bookworm 與 Ubuntu noble 的檔案清單未見 ppm[S9]。不依賴第三方預建映像 |
| 網路 | 只在 compose 內部網路，不設 `ports:` |
| TLS | 只聽 LDAPS（636）與容器內 `ldapi:///`。自建 CA 於首次啟動產生到 volume 並保留；伺服器憑證主機名為服務名，每次啟動由同一 CA 重簽。私鑰不進 Git、不進映像。SAN 為 `DNS:openldap`、`IP:127.0.0.1`（不放 `localhost`：libldap 比對時會把它換成本機 FQDN）。憑證設定見[S7] |
| 連線要求 | `olcSecurity: simple_bind=128`、`olcDisallows: bind_anon`、`olcRequires: authc` |
| 機密 | 服務帳號密碼首次啟動自動產生到 volume，可用環境變數 `LDAP_SERVICE_PASSWORD` 覆寫。identity-api 只唯讀掛載放 CA 公開憑證與服務帳號密碼的 volume；CA 與伺服器私鑰在另一個 volume。不設 rootdn 密碼 |
| identity-api | Dockerfile 加裝 `libldap2`：`mcr.microsoft.com/dotnet/aspnet:10.0` 是 Ubuntu 24.04，未內含（2026-12-24 實際執行映像確認，套件庫候選版本 2.6.10） |
| 啟動相依 | identity-api **不可** `depends_on: openldap: service_healthy`：LDAP 掛掉時服務仍要能啟動、資料庫帳號仍要能登入 |
| 健康檢查 | `/health` 增加 LDAP 項目，失敗回 `Degraded`（HTTP 200），不可 `Unhealthy`。由 [#125](https://github.com/yaochangyu/auth-platform/issues/125) 實作 |
| 設定 | `Ldap__Url`、`Ldap__BaseDn`、`Ldap__ServiceDn`、`Ldap__ServicePasswordFile`（服務帳號密碼檔的路徑，compose 內為 `/ldap-client/service-password`；**使用時才讀檔**：identity-api 不等 openldap，啟動時檔案可能還不存在）、`Ldap__TimeoutSeconds`（預設 3；Linux 的 bind 不受 `LdapConnection.Timeout` 控制，改由程式設 libldap 的 `LDAP_OPT_TIMEOUT`（秒數取本設定），連線與 TLS 階段另須容器環境變數 `LDAPNETWORK_TIMEOUT`，§4.1）。未設定 `Ldap__Url` 時，LDAP 帳號一律回 503、LDAP 管理端點回 503 |
| 備份 | `slapcat -n 1` 匯出（保留 `entryUUID`），與 PostgreSQL 備份同時間點。還原：清空資料 volume 後執行映像的 `restore` 指令（步驟見 README） |
| 設定與資料 | `cn=config` 每次啟動由映像重建；政策與基礎條目只在資料 volume 為空時寫入，之後修改須另行套用 |

### 2.2 目錄結構

```
dc=auth,dc=1111,dc=com.tw
├─ ou=people     uid=<members.id>   objectClass: inetOrgPerson
├─ ou=services   cn=identity-api    （受限的服務帳號）
└─ ou=policies   cn=default         objectClass: pwdPolicy, pwdPolicyChecker
                 cn=services        服務帳號專用政策
```

`uid` 用會員 Id：Email 變更不必改 DN，DN 不含任何使用者輸入（無 LDAP injection 面）。`mail`、`cn` 只供辨識（`super_admin` 改 Email 時同步），登入查找一律走資料庫。

## 3. 資料模型

| 欄位／條件 | 說明 |
|---|---|
| `members.auth_source` | `text not null default 'database'`，值 `database`／`ldap`；建立後不可變更 |
| `members.ldap_entry_uuid` | `uuid null`，唯一（過濾索引 `is not null`） |
| Email 唯一索引 | 現行 `(email)` 改為 `lower(email)` 唯一：建立員工帳號、註冊、社群建立、變更 Email 一律不分大小寫比對（**預設**） |
| check | `auth_source <> 'ldap' or (password_hash is null and ldap_entry_uuid is not null)` |
| check | `role <> 'super_admin' or auth_source = 'database'` |
| check | `role <> 'member' or auth_source = 'database'` |
| check | `role <> 'employee' or auth_source = 'ldap'` |
| `members.role` | `member`／`employee`／`admin`／`super_admin`。`admin` 可為任一來源 |
| `members.password_changed_at` | 沿用。LDAP 帳號是 `pwdChangedTime` 的鏡像 |

- **`password_hash is null` 不再等於「沒有密碼」**。新增單一判斷 `HasPassword = auth_source == 'ldap' || password_hash 非空`，[§12](#12-受影響位置) 列出所有要改的地方。
- LDAP 帳號不寫 `password_histories`（歷史由 ppolicy 保存）。
- 到期鏡像值供 `PasswordExpiryGuard` 與 14 天提醒使用，不必每次請求查 LDAP。鏡像時機：建立／重設、每次密碼比對成功、改密碼成功、定期比對。
  - 本設計設了 `pwdMaxAge`，因此新增與修改密碼 ppolicy 都會寫 `pwdChangedTime`[S2]。
  - 自助重設的資格判斷**讀 LDAP 現值**，不用鏡像。

## 4. 憑證驗證介面

```csharp
// 依 member.AuthSource 分派；沒有 fallback。登入入口決定查哪一種帳號（§5.2）。
public interface ICredentialVerifier
{
    // 目錄無法使用時丟 DirectoryUnavailableException（→ 503），不可回 false。
    Task<bool> VerifyAsync(Member member, string password, CancellationToken ct);
}

public interface IDirectoryAccounts   // 只有 LDAP 帳號用
{
    Task<Guid> CreateAsync(Member member, string temporaryPassword, CancellationToken ct);   // 回 entryUUID
    Task ChangeOwnPasswordAsync(Member member, string current, string next, CancellationToken ct); // 本人身分
    Task SetPasswordAsync(Member member, string password, bool mustChange, CancellationToken ct); // 服務帳號：重設／到期自助重設
    Task SetDisabledAsync(Member member, bool disabled, CancellationToken ct);
    Task<DirectoryPasswordState> ReadStateAsync(Member member, CancellationToken ct);       // pwdChangedTime、pwdReset、pwdEndTime、entryUUID
}
```

| 項目 | 作法 |
|---|---|
| `LoginGuard` | `PasswordAsync` 的 `Func<bool> verify` 改為 `Func<Task<bool>>`。目錄例外往外拋，交易回復，**不計失敗、不退避** |
| 空密碼 | 驗證前一律拒絕。帶 DN、密碼長度 0 的 simple bind 是「unauthenticated」匿名狀態，不是身分驗證[S10] |
| 連線 | 本人 bind 每次開新連線、用完即關，不入池；`ProtocolVersion = 3`、`AuthType.Basic`、LDAPS。`LdapConnection.Timeout` 對 Linux 的 bind 無效，bind 由 `LDAP_OPT_TIMEOUT` 限制（§4.1） |
| 比對成功後 | bind 成功後用服務帳號讀 `entryUUID`（須與資料庫相符，否則拒絕並記 `ldap.drift`）、`pwdReset`、`pwdChangedTime` |
| 改自己密碼 | 以本人身分 bind，再送 Password Modify extended operation（RFC 3062）[S11]，經 TLS 送明文由 LDAP 雜湊。`pwdReset` 狀態的連線也允許此操作[S2] |
| super_admin 重設 | 服務帳號以單一 Modify 同時寫 `userPassword`（明文）與 `pwdReset: TRUE`，需 `ppolicy_hash_cleartext`[S1] |
| 到期自助重設 | 服務帳號 Modify 只寫 `userPassword`，不帶 `pwdReset`。非 `manage` 身分修改時 ppolicy 不會自動加 `pwdReset`[S2]（已驗證） |
| 不用 rootdn | rootdn 不受部分政策限制（例如歷史比對）[S1]。**`manage` 權限同樣會略過品質與歷史檢查**[S2]，服務帳號對 `userPassword` 只給 `=w`，不可給 `manage` |

### 4.1 .NET on Linux

- `System.DirectoryServices.Protocols` 在 Linux 呼叫 `libldap.so.2`，找不到時退回 2.6／2.5／2.4 版本名[S12]。
- `SecureSocketLayer = true` 時使用 `ldaps://`[S13]。
- **逾時**：`LdapConnection.Timeout` 對 Linux 的 bind 無效（bind 是同步呼叫，不帶逾時參數）。兩個設定各管一段、分開計時，缺一不可：
  - 連線與 TLS 階段：容器環境變數 `LDAPNETWORK_TIMEOUT`（行程啟動前設定）。
  - 等待 bind 回應：`ldap_set_option(NULL, LDAP_OPT_TIMEOUT, …)`（P/Invoke）。.NET 不公開連線 handle，只能設全域值再建立連線，兩步須上鎖。未設定時背景執行緒與連線不會釋放（[#183](https://github.com/yaochangyu/auth-platform/issues/183)）。
- **密碼政策回應控制項**：函式庫沒有內建型別[S14]。`Bind()` 拿不到；Password Modify 被拒時可從 `DirectoryOperationException.Response.Controls` 取得（OID `1.3.6.1.4.1.42.2.27.8.5.1`）。
- **連線後停止回應**：bind 完成後伺服器才停止回應時，`LDAPNETWORK_TIMEOUT=3` **無效**，`LdapConnection.Timeout = 3 秒` **不可靠**（超過 30 秒未返回；.NET 10 傳給 libldap 的 timeval 版面錯誤，[dotnet/runtime#136587](https://github.com/dotnet/runtime/pull/136587)，12.0 才修，在此之前 bind 之後的背景連線可能久久不釋放）；`SessionOptions.SendTimeout` 在 Linux 丟例外，`BeginSendRequest` 的逾時參數同樣不可靠。#125 須在應用程式對整個 LDAP 操作設期限（例如 `Task.WaitAsync`）；逾時後該呼叫仍占一條執行緒，返回前不可 `Dispose` 連線。寫入類操作逾時時結果未知（§5.1）。
- **訊號中斷**：libldap 等待回應時被訊號中斷（實測由子行程結束的 `SIGCHLD` 觸發）會丟 `LdapException` 81，但伺服器可能已完成寫入；併發壓力下約 1% 操作失敗。解法是建立第一個連線前呼叫 `ldap_set_option(NULL, LDAP_OPT_RESTART, on)`（P/Invoke；.NET 無對應選項，libldap 也不讀 `LDAPRESTART` 環境變數），設定後 9000 次操作 0 失敗。**#125 必須照做**（`tests/LdapProbe/Ldap.cs`）。
- 改密碼被拒以控制項錯誤碼 5（強度不足）／8（歷史或沿用目前密碼）分辨原因，不比對訊息文字。`pwdReset`、`pwdChangedTime` 直接讀屬性。
- 伺服器錯誤訊息可能含員工 DN，不可直接回給前端。
- **例外型別**：密碼錯誤是 `LdapException` 49；連不上與 TLS 失敗都是 81。明文與空密碼 bind 被拒丟 `DirectoryOperationException`，且 `Response` 可能是 null，[#125](https://github.com/yaochangyu/auth-platform/issues/125) 須一併處理。
- **CA 信任**：`LDAPTLS_CACERT`（產品使用），或 `TrustedCertificatesDirectory` ＋ `StartNewTlsSessionContext`[S15]（可在同一行程切換 CA，供測試用）。不可停用憑證驗證。

## 5. 流程

管理操作都要求 Bearer ＋ `sid`（比照 #111）並重新輸入自己的密碼（`PasswordReentryGuard`）。

### 5.1 兩邊寫入的順序

LDAP 與 PostgreSQL 沒有共同交易。密碼異動一律：

1. 開資料庫交易，寫完 Session 撤銷、戳記、稽核等（未提交）。稽核寫不進去 → 503，**LDAP 不動**（維持 #113 D4）。
2. 呼叫 LDAP。失敗 → 回復交易。
3. 提交。

殘留情況：LDAP 成功但提交失敗（或 LDAP 逾時但實際已寫入）。此時密碼已換、Session 未撤銷、沒有稽核。由定期比對（§9）發現 `pwdChangedTime` 與鏡像不符後補撤銷並記 `ldap.drift`。

### 5.2 登入

單一登入頁、`POST /auth/login` 請求格式不變。依 Email 或已驗證手機找到帳號後，由 `auth_source` 決定比對方式。社群登入按鈕照舊顯示給所有人。

順序：查會員 → `LoginGuard`（停用 → 退避 → 比對）→ `Pending`／停權 → 第二因子 → `pwdReset` 或到期 → 建立 Session。

- 查無帳號時維持現行的假雜湊比對，**不**連 LDAP：若對不存在的帳號也做 bind，LDAP 故障時「不存在」回 503、「一般帳號」回 401，反而洩漏一般帳號是否存在。
- `pwdReset`：回 `403 password-expired` ＋ `changeToken`，`details.trigger = "reset"`，畫面為「請設定新密碼」。
- 停用中的員工帳號 bind 會失敗，回一般的 `401 invalid-credentials` 並計失敗（不像資料庫帳號回 `403 member-suspended`）。

**同一瀏覽器只保留一個登入**：建立新 Session 時，若請求帶著**另一個會員**的有效 Session Cookie，撤銷舊 Session。

- 放在 `SessionCookie.SignInAsync` 這個唯一的簽入點（密碼登入、第二步、到期改密碼、社群登入、社群註冊完成都經過它；初始設定不自動登入，不在此列）。匿名端點以 `AuthenticateAsync(Cookie 方案)` 讀取舊身分。
- 只在**新登入完全成功**時執行；密碼錯、停在 2FA 或改密碼步驟時，舊登入不動。
- 適用任何兩個不同會員（**預設**）。
- 效果：舊身分的第一方 Token（admin-web、developer-web，帶 `sid`）換票即失敗，admin-api 立即拒絕；developer-api 上已發出的 Access Token 最長 15 分鐘仍有效。
- 第三方 Token 同樣綁定 Session，隨舊 Session 失效（§5.10）。第三方自己的登入狀態不由本平台控制。

### 5.3 改密碼

| 情境 | 作法 |
|---|---|
| 主動改密碼 `PUT /member/password` | `PasswordReentryGuard` → §5.1 → 本人身分 exop。撤銷其他 Session、清信任裝置、撤銷第三方 Token（同現行） |
| 首次登入／重設後 `POST /auth/expired-password` | **LDAP 帳號須多帶 `currentPassword`**（臨時密碼）：本人身分改密碼需要舊密碼，伺服器不保存它。`changeToken` 仍必填（證明已過 2FA）。`currentPassword` 錯誤走 `LoginGuard` |
| 到期 | 本人 bind 會失敗，走 §5.6 |

### 5.4 到期（LDAP 帳號）

條件：`pwdReset` 不為 `TRUE`，且 `now - pwdChangedTime > 180 天`。寬限 0，所以 bind 一律失敗[S2]。

| 位置 | 行為 |
|---|---|
| 登入 | 應用程式分不出「到期」與「密碼錯」（見 §4.1 回應控制項），回一般的 `401` 並計失敗。**不可**未驗密碼就回「已到期」。登入頁固定顯示「員工超過 180 天未變更密碼者，請使用『忘記密碼』」 |
| 到期前 14 天 | 沿用 #113：應用程式以鏡像值提示 |
| 既有 Session | `PasswordExpiryGuard` 照 #113 限制；`/password-expired` 頁對 LDAP 帳號改為「寄送重設信」 |
| 敏感操作重新輸入密碼 | `PasswordReentryGuard` 先看鏡像，已到期回 `403 password-expired`，不 bind、不計失敗。因此「登出所有裝置」要先重設密碼（單一裝置登出不受影響） |

臨時密碼（`pwdReset = TRUE`）不受 `pwdMaxAge` 限制[S2]，沒用過也不會自己失效。

### 5.5 建立員工帳號（super_admin）

1. 輸入 Email、顯示名稱。**任何**帳號（不分來源、大小寫、狀態）已使用該 Email 即回 409。佔用者是一般帳號時依 §5.12 處理。
2. 產生臨時密碼（符合政策的亂數）。
3. LDAP 新增條目（`userPassword`、`pwdReset: TRUE`），取得 `entryUUID`。
4. 資料庫交易：新增會員（`Active`、`role = employee`、`auth_source = ldap`；`EmailVerifiedAt = null`，§5.9）＋稽核 `member.ldap_create`。
5. 第 4 步失敗 → 刪除剛建立的 LDAP 條目；刪除也失敗則由定期比對列為孤兒。
6. 臨時密碼在回應畫面顯示一次，不落資料庫、日誌、稽核、信件；回應加 `Cache-Control: no-store`。關掉畫面後只能重設。

不能把既有帳號轉成員工帳號。

### 5.6 重設密碼

**super_admin 重設**（對象須為 `auth_source = ldap`，任何時候皆可）：

1. §5.1：撤銷全部 Session、信任裝置、戳記、未用權杖、清登入停用與退避、稽核 `member.ldap_password_reset`、通知信（不含密碼）。
2. 服務帳號 Modify（`userPassword` ＋ `pwdReset: TRUE`），臨時密碼顯示一次。
3. 停用中的帳號可重設但不因此啟用。

**到期自助重設**（Email）：

1. 沿用現行「忘記密碼」入口與 `POST /auth/forgot-password`，冷卻鍵不變。
2. 回應一律相同。此端點**不連 LDAP**：以資料庫鏡像值判斷是否到期，所以不會回 503，耗時也不因員工帳號而不同（**預設**）。
3. 員工帳號 `Active` 且鏡像值超過 180 天 → 寄 15 分鐘單次權杖。其他情況 → 寄「請洽管理員重設」，不發權杖。
4. `POST /auth/reset-password` 用權杖時**讀 LDAP 現值**檢查 §5.4 條件（鏡像看不到 `pwdReset`，期間也可能已被重設或停用），不符視同權杖無效；LDAP 故障回 503，權杖不核銷。
5. §5.1 順序寫入新密碼（不帶 `pwdReset`）；撤銷全部 Session、清登入停用與退避（同現行重設）。不直接登入，仍須登入並通過 2FA。用信件連結重設成功即證明持有信箱，同時寫入 `EmailVerifiedAt`。Email 尚未驗證的員工同樣可收到期重設信。

品質與歷史（目前＋前 3 次）照常由 ppolicy 檢查。到期又累計 100 次停用的帳號，自助重設會一併解除停用。

### 5.7 停用／啟用（新功能）

現況**沒有**任何停權功能（沒有程式會把會員設為 `Suspended`，#111 明列不做）。

- 誰：`admin`、`super_admin`。對象：`member`、`employee`。
- **任何人都不能直接停用 `admin`／`super_admin`**：回 `409`，須先撤銷管理員身分（`super_admin` 先降級再撤銷）。
- 只能停用 `Active` 帳號（避免 `Pending` 帳號經「停用再啟用」跳過 Email 驗證）。
- 端點：`GET /api/v1/admin/members?email=`、`POST /api/v1/admin/members/suspensions`、`POST /api/v1/admin/members/reinstatements`（路徑不含會員 Id，理由同 #111）。
- 停用（兩種來源相同）：`Suspended`、輪替戳記、撤銷 Session／授權／Token／信任裝置／未用權杖、連帶斷路（§5.8）、稽核 `member.disable`、通知信。
- 員工帳號：資料庫提交後再寫 LDAP `pwdEndTime`。LDAP 失敗時登入已被資料庫擋下，回應標示「目錄尚未同步」，由定期比對補寫。啟用時反過來：先在交易內改狀態並寫稽核，再清 `pwdEndTime`，成功才提交。
- **不可用 `pwdAccountLockedTime`**：它只在 `pwdLockout = TRUE` 時生效[S1]。`pwdEndTime` 不受此限[S2]。
- 登入 100 次失敗造成的「停用密碼登入」不是停權，不觸發斷路。

### 5.8 停權連帶斷路

停權時，對該會員名下**狀態為 `Active`** 的每個開發者應用，執行與緊急斷路相同的動作：作廢 API Key、作廢該 Client 的全部授權與 Token（含其他會員授權給它的）、Client 標記 `suspended`、狀態改 `Suspended`、逐一寫稽核 `application.suspend`（`details` 註明因停權與會員 Id）。

| 應用目前狀態 | 停權時 | 原因 |
|---|---|---|
| `Active` | 斷路 | |
| `Suspended`（已被管理員斷路） | 不動 | |
| `PendingReview`、`Rejected` | 不動 | 沒有可用的金鑰與 Token。若改為 `Suspended`，之後「取消停用」會直接變 `Active`，繞過審核 |

- 停權中會員的應用**不可核准或取消停用**：admin-api 先依應用取得 `owner_member_id`，以 `FOR SHARE` 鎖定會員列後，再 `FOR UPDATE` 鎖定應用列（與停權同一順序：會員列 → 應用列）並檢查擁有者狀態，回 `409`。
- 已發出的 developer-api Access Token 最長 15 分鐘仍有效；停權前鎖定並斷路，期間建立的新應用仍是 `PendingReview`，且無法被核准。

**復權**：比照緊急斷路現況。

- 復權只恢復會員帳號，**應用維持 `Suspended`**（**預設**）；由 `admin` 在應用審核頁逐一「取消停用」（現行 `PUT /api/v1/admin/applications/{id}/status`）。因此不會誤把停權前就被斷路的應用一起打開。
- 取消停用只解除 Client 的停用標記；已作廢的授權、Token、API Key **不復原**：開發者要重建 API Key，使用者要重新授權。
- Client Secret 與 Redirect URI 等設定原樣保留（現行斷路器即如此）。
- 復權回應列出該會員仍為 `Suspended` 的應用，提示管理者處理。

**實作位置**：

| 位置 | 變更 |
|---|---|
| `apps/auth-shared` | 把 `ApplicationStatusService.TripAsync` 的斷路邏輯與 `developer_applications`、`developer_api_keys` 的最小對應抽為共用，兩個服務同一份 |
| identity-api 停權 | 與停權同一個資料庫交易內呼叫；鎖定順序：會員列 → 應用列。identity-api 因此開始寫入 developer-api 擁有的兩張表（ADR-0017 記錄） |
| admin-api `ApplicationStatusService` | 改用共用邏輯；核准／取消停用前檢查擁有者未停權 |
| admin-api 應用清單／詳情、admin-web | 顯示擁有者停權 |
| developer-web | 停用原因沿用現行 `Suspended` 顯示，不另改 |
| 稽核 | `member.disable` 的 `details` 記連帶斷路的應用數；每個應用另有一筆 |
| 通知信 | 停權信列出被斷路的應用名稱 |
| 測試 | identity-api 的 Testcontainers 需要 developer-api 的資料表；全新環境表不存在時停權要能運作（**待驗證**啟動順序） |

### 5.9 員工 Email

**驗證**

- 建立時 `EmailVerifiedAt = null`。首次登入後，會員中心提示驗證；`POST /api/v1/member/email/verification`（限本人、LDAP 帳號、60 秒冷卻）寄驗證信。
- `#117` 起 `VerifyEmailHandler` 只服務 `EmployeeEmailVerification`（只寫 `EmailVerifiedAt`，不改狀態）；一般會員舊 `EmailVerification` 權杖一律回 `410`。
- 未驗證不阻擋登入（**預設**）。

**OAuth claim**

- `email_verified` 依 `EmailVerifiedAt`（現行邏輯），員工驗證前為 `false`。
- 新增 `account_type`：`general`／`employee`（依 `auth_source`，與角色無關），隨 `openid` 放在 ID Token 與 UserInfo（**預設**），並列入 discovery 的 `claims_supported`。
- 第三方仍可能忽略這兩個 claim 而以 Email 併帳；整合文件須要求以 `sub` 識別。

**變更**

- 員工（`auth_source = ldap`，含 LDAP 來源的 `admin`）不可自行改：變更 Email 端點回 `403`，member-web 隱藏入口。
- `super_admin` 修改：`POST /api/v1/admin/employees/email-changes`（需重新輸入密碼）。和**所有**帳號比對重複（佔用者處理同 §5.12）；更新 `members.email`、清 `EmailVerifiedAt`、作廢未用權杖（舊信箱裡的重設連結要失效）、撤銷 Session、稽核 `member.email_change`、通知新舊信箱；再更新 LDAP `mail`（失敗由定期比對補寫）。

### 5.10 第三方 Token 綁定 Session

修訂 ADR-0012，見 [ADR-0018](../adr/0018-bind-third-party-tokens-to-session.md)。適用**所有帳號**。

**作法**（#122 已實作）：`AuthorizationController` 對所有 Client 放 `sid`；`TokenController` 換票時以 `SessionStore.CheckAsync` 檢查並更新活動時間。瀏覽器 Cookie 的重發改看 Cookie 自己的簽發時間（距今滿 5 分鐘即重發），換票先更新了活動時間時 Cookie 仍會延長。

**哪些動作讓第三方 Token 失效**

| 動作 | 失效範圍 | 與現況差異 |
|---|---|---|
| 登出 | 該 Session 授權的 Token | 新 |
| 單一裝置登出（裝置清單） | 同上 | 新 |
| 同瀏覽器切換帳號（§5.2） | 舊 Session 授權的 Token | 新 |
| 登出所有裝置、改密碼、重設密碼 | 該會員全部第三方 Token（含目前裝置） | 不變 |
| 停權、角色指派／撤銷 | 全部 Session，Token 隨之失效 | 新增停權、`super_admin` 異動 |

只清瀏覽器 Cookie 或關閉瀏覽器不會通知伺服器，Session 到期前 Token 仍有效。同意紀錄保留：重新登入後再授權不需重新同意。

**Session 到期與 `offline_access`**

- Session 過期（閒置 14 天或建立滿 30 天）等同失效。
- 第三方以 Refresh Token 換票成功時更新 Session 最後活動時間（沿用 5 分鐘節流）。否則只用第三方 App、沒回平台的人 14 天就被登出。這是新行為：目前換票只讀不寫。
- 因此 `offline_access` 最長維持到登入後 30 天，之後須重新登入授權。
- OpenIddict 的 Refresh Token 效期預設滑動[S16]，原本常用的第三方可無限期延續；綁定後以 30 天為限。
- **接受的限制**：Session Cookie 維持 14 天。瀏覽器超過 14 天沒有活動、Cookie 過期，但第三方持續換票讓 Session 還活著時，在該瀏覽器登入另一帳號**撤不到**舊 Session，舊身分的第三方 Token 會留到 30 天上限。可由本人在裝置清單登出該 Session，或「登出所有裝置」。

**實際失效時間**

| 使用端 | 登出後多久失效 |
|---|---|
| Refresh Token 換票 | 立即（下一次換票回 `invalid_grant`） |
| `/connect/userinfo` | 立即（本次新增 Session 檢查） |
| identity-api 的 Bearer 端點 | 立即（現行 `OnTokenValidated` 看到 `sid` 就查） |
| admin-api 管理端點 | 立即（查 Session） |
| developer-api、只驗 JWT 的資源伺服器 | 最長 15 分鐘（Access Token 效期）**加上 `ClockSkew`**。.NET 預設 300 秒[S17]，developer-api 未覆寫，實際最長約 20 分鐘 |
| 第三方自己建立的登入 Session | **不會失效**，直到它自己過期或它換票／查 UserInfo 而發現 |

因此「第三方同一時間只看到一個身分」僅對會回平台換票或查詢的第三方成立；只在登入時讀一次 ID Token 的第三方不受影響。整合文件須要求第三方在換票失敗時結束自己的 Session。

**安全確認**：`sid` 不代表第一方。`FirstPartyOnly` 只收 Cookie，`Administrator` 另需 `admin_api` 範疇與角色，第三方不會因帶 `sid` 多出權限。以 BDD 覆蓋。identity-api 的 Bearer 檢查會更新最後活動時間，第三方呼叫 member-api 也因此算活動（與「第三方換票算活動」一致）。

**升版**：沒有 `sid` 的 Refresh Token 一律拒絕，使用者重新登入授權。已發出的 Access Token 最長 20 分鐘自然失效。

**受影響位置**

| 位置 | 變更 |
|---|---|
| `OAuth/Controllers/AuthorizationController.cs` | 第三方也放 `sid` |
| `OAuth/Controllers/TokenController.cs` | 拒絕無 `sid` 的 Refresh Token；第三方換票更新活動時間 |
| `OAuth/ISessionDirectory.cs`、`DatabaseSessionDirectory.cs` | 維持唯讀，供 UserInfo 使用；換票改用 `SessionStore` |
| `Program.cs`（Cookie 驗證） | 依 Cookie 簽發時間重發 |
| `OAuth/Controllers/UserInfoController.cs` | 檢查 Session |
| `OAuth/Controllers/ConsentController.cs` | `offline_access` 說明「長期授權」改寫 |
| `Handlers/SessionDevicesHandler.cs`、`LogoutAllDevicesHandler.cs` 文案、member-web 裝置清單 | 告知單一裝置登出也會中斷第三方應用 |
| `docs/specs/identity-api-v1.yaml`、`member-center-spec.md`、`api-scenarios.md`、developer-web 整合說明 | 效期與失效行為 |
| `apps/demo-hub` | 換票失敗時清掉站台 Session、顯示原因 |
| `GLOSSARY.md` | Session 定義納入第三方 Token |

### 5.11 員工 Email 與一般帳號的入口

| 路徑 | 現況 | 變更 |
|---|---|---|
| 社群登入，提供者回傳員工的 Email | 同 Email 會員存在：雙方都已驗證就**自動綁定並登入**，否則 `link-required`；不會另建帳號 | 找到的是 `auth_source = ldap` 時，**在自動綁定之前**就回 `link-required`，不綁定、不建帳號。沿用同一結果代碼，不讓人分辨是否為員工；提示文字加「部分帳號不支援社群登入」 |
| 社群登入，提供者沒給 Email，使用者補填員工 Email | `IsEmailTakenAsync` 比對所有會員 → `409 email-taken` | `#143` 後回固定 `202` 並寄「您已有帳號」通知信，不建帳號 |
| 社群登入，提供者回傳**其他** Email（如私人信箱） | 建立一般帳號 | 不變：系統無法得知是同一人 |
| 會員中心綁定社群帳號 | 允許 | 員工帳號拒絕（403） |
| 已綁定在一般帳號的社群身分，其 Email 後來成為員工 Email | 依（提供者, `sub`）登入該一般帳號 | 不變（**預設**）：不會進到員工帳號、不建帳號 |
| 註冊員工 Email | 非 `Pending` 回 `409 email-already-active`（區分大小寫） | `#117` 後 `/register` 不分大小寫一律回固定 `200` 並寄「您已有帳號」通知信；`/register/complete` 遇既有帳號回 `409 email-already-active` |
| 忘記密碼 | 不分大小寫查找 | §5.6；回應相同 |
| 變更 Email 成員工 Email | 區分大小寫比對 | 改不分大小寫 |
| 初始設定以員工 Email 升級 | 驗資料庫密碼 | 拒絕 LDAP 帳號 |

**探測風險**

| 管道 | 外部能得知 | 處置 |
|---|---|---|
| LDAP 故障時登入回 503 | 該 Email 是員工帳號 | 定案接受 |
| 登入耗時（LDAP bind 與 PBKDF2） | 可能分辨員工帳號 | 殘留風險 |
| 停權帳號：員工回 401、一般回 403 | 只有知道密碼的人看得到 403 | 可接受 |
| 註冊回 409 | Email 已被使用（不分類型） | 與現況相同 |
| 社群 `link-required` | Email 已被使用（不分類型） | 與現況相同 |
| 忘記密碼 | 無：回應與耗時一致 | — |

### 5.12 公司 Email 被一般帳號佔用

適用於建立員工帳號與 `super_admin` 修改員工 Email。撞到一般帳號時回 `409 …/errors/email-in-use`，回應（僅 `super_admin` 可見）含佔用帳號的 `memberId`、狀態、角色、是否已驗證。

| 佔用者 | 處理 |
|---|---|
| `EmailVerifiedAt` 有值 | 由本人改 Email 後再建立。有密碼者用現行變更 Email；只有社群登入者先用 Email 驗證碼設定密碼 |
| `EmailVerifiedAt` 為空（`Pending`，或提供者未驗證 Email 的社群帳號） | `super_admin` 確認後作廢其 Email |
| 角色為 `admin`／`super_admin` | 不可作廢，須先撤銷或降級 |
| 另一個員工帳號 | 一般的重複錯誤 |

**作廢 Email（新功能）**

- 介面：建立員工帳號與修改員工 Email 的請求加選填欄位 `releaseUnverifiedMemberId`，不另開端點，作廢與建立在**同一個資料庫交易**，不留下可被重新佔用的空檔。需重新輸入密碼。
- 交易內鎖定佔用者資料列，重查：資料庫來源、`EmailVerifiedAt` 為空、角色 `member`、Email 仍相同；不符回 `409`。
- 動作：Email 改為 `<members.id>@void.invalid`（`.invalid` 為保留網域）；作廢所有未用權杖與 Email 驗證碼；輪替 Security Stamp；撤銷 Session、第三方 Token、信任裝置；稽核 `member.email_void`（`details` 含原 Email 與操作原因）。
- **不停權、不刪除**，狀態與其他登入方式保留。不寄通知：原 Email 就是公司信箱。

**作廢後該帳號**

| 原帳號 | 結果 |
|---|---|
| `Pending` | 驗證連結失效，永遠無法啟用 |
| 社群登入的 `Active` | 仍可用社群登入；`email` claim 為佔位值、`email_verified = false`。沒有密碼且 Email 未驗證，**無法自行換回可用的 Email** |

**受影響位置**

| 位置 | 變更 |
|---|---|
| identity-api 員工帳號管理（新）、`admin-api-v1.yaml`／`identity-api-v1.yaml` | `409` 內容、`releaseUnverifiedMemberId` |
| `Security/SecurityAudit.cs`、稽核動作篩選 | `member.email_void` |
| `Workers/EmailDispatchWorker.cs` | 收件者為 `@void.invalid` 時不寄、直接標記完成（各寄信處不必改） |
| 註冊、變更 Email、社群補填 Email 的 Validator | 拒收 `@void.invalid` |
| admin-web | 衝突對話框：顯示佔用帳號、確認作廢 |
| 資料庫 | 不需改結構 |
| BDD | 已驗證／未驗證／管理者佔用、作廢與驗證併發、作廢後舊驗證連結失效 |

**限制**：已驗證的佔用者無法聯絡、已停權，或公司信箱轉給新人而舊持有者的帳號仍在時，本設計沒有讓 `super_admin` 介入的方法。

## 6. 角色與權限

| 功能 | member | employee | admin | super_admin |
|---|:-:|:-:|:-:|:-:|
| 會員中心、開發者後台（擁有者隔離不變） | ✔ | ✔ | ✔ | ✔ |
| 應用審核／斷路、稽核查詢 | ✘ | ✘ | ✔ | ✔ |
| 停用／啟用 `member`、`employee` | ✘ | ✘ | ✔ | ✔ |
| 指派／撤銷 `admin` | ✘ | ✘ | ✘ | ✔ |
| 新增／降級 `super_admin`（不可降級自己） | ✘ | ✘ | ✘ | ✔ |
| 建立員工帳號、重設 LDAP 密碼、修改員工 Email | ✘ | ✘ | ✘ | ✔ |
| 密碼來源 | 資料庫 | LDAP | 資料庫或 LDAP | 資料庫 |
| 2FA | 自選 | 自選 | 自選 | 強制 |

角色異動：

| 從 → 到 | 條件 |
|---|---|
| `member` → `admin` | 資料庫帳號、`Active`（現行 #111） |
| `employee` → `admin` | LDAP 帳號、`Active` |
| `admin` → `member`／`employee` | 依 `auth_source`：資料庫回 `member`，LDAP 回 `employee`（**預設**） |
| `admin` → `super_admin` | 資料庫帳號、`Active`（**預設**：不可從 `member` 直接升） |
| `super_admin` → `admin` | 不可是自己（**預設**：降一級，不直接變 `member`） |

- `admin` **失去**目前（#111）指派／撤銷管理員的能力。
- 「至少一位啟用中的 `super_admin`」：所有角色異動與停用在 `pg_advisory_xact_lock(hashtext('administrator-roles'))` 內重查操作者仍有權限；不可對自己降級或停用。
- 角色異動的副作用沿用 #111（戳記、撤銷 Session、稽核、通知信）。

### 6.1 super_admin 強制 2FA

「已啟用」＝有 `two_factor_credentials.enabled_at` 或 `email_otp_factors`。未啟用時（即使已登入）：

| 位置 | 行為 |
|---|---|
| identity-api Cookie 端點 | 只放行：2FA 查詢／設定／啟用／寄碼、密碼狀態與變更、個人資料查詢、登出；其餘 `403 …/errors/two-factor-required` |
| `GET /connect/authorize`、consent | 302 到 member-web `/two-factor`；`prompt=none` 回 `interaction_required` |
| `/connect/token` | `super_admin` 且含 `admin_api` 範疇時回 `invalid_grant` |
| identity-api 與 admin-api 的管理授權政策 | 查資料庫現值時一併要求已啟用 2FA |
| 解除第二因子 | `super_admin` 不可解除最後一種（409） |

順序：密碼到期先於 2FA 要求（到期時 2FA 設定本來就被擋）。復原碼與第二因子全失的最後手段仍是部署者改資料庫。

## 7. ppolicy 設定

```
overlay ppolicy
  olcPPolicyDefault:       cn=default,ou=policies,<base>
  olcPPolicyCheckModule:   /usr/lib/ldap/ppm.so
  olcPPolicyHashCleartext: TRUE
```

（`cn=config` 屬性名稱已以 slapd 2.6.10 驗證，實際設定見 `tools/openldap/config.ldif`；語意見[S1][S4]。）

| 屬性 | 值 | 說明 |
|---|---|---|
| `pwdAttribute` | `userPassword` | |
| `pwdCheckQuality` | `2` | 伺服器無法檢查就拒絕[S1] |
| `pwdUseCheckModule` | `TRUE` | 2.6 的寫法[S3] |
| `pwdMinLength` | `8` | 單位是 byte[S1] |
| `pwdMaxLength` | `512` | 單位是 byte；128 個字最多 512 byte。字數上限由應用程式檢查 |
| `pwdInHistory` | `3` | 另外一律擋目前密碼，歷史存的是舊值[S2]，合計 4 組，同 #113 |
| `pwdMustChange` | `TRUE` | 管理員設定的密碼須先改[S1] |
| `pwdAllowUserChange` | `TRUE` | |
| `pwdSafeModify` | `FALSE` | `TRUE` 會要求重設時附舊密碼[S2] |
| `pwdLockout` | `FALSE` | 已定案 |
| `pwdGraceAuthnLimit` | `0` | 已定案 |
| `pwdMinAge` | `0` | |
| `pwdMaxAge` | `15552000`（180 天） | 須與應用程式 `PasswordPolicy.MaxAge` 一致 |
| `pwdExpireWarning` | `1209600`（14 天） | 提示實際由應用程式做 |

**服務帳號政策** `cn=services,ou=policies`：`pwdMaxAge 0`、`pwdMustChange FALSE`、`pwdLockout FALSE`，服務帳號以 `pwdPolicySubentry` 指定。服務帳號**不可**套用 `cn=default`：換密碼會被加上 `pwdReset`、180 天後到期，所有員工的 LDAP 功能中斷。

`ppm` 的 `pwdCheckModuleArg`（base64）：`minQuality 4`，`class-upperCase`、`class-lowerCase`、`class-digit`、`class-special` 各 `min=1`；`checkRDN 0`、`useCracklib 0`[S3]。

**特殊符號＝ASCII 標點**（32 個：U+0021–002F、003A–0040、005B–0060、007B–007E；不含空白、中文、全形）。

- 應用程式 `MustBeStrongPassword` 的 `[^A-Za-z0-9]` 改為只比對上列範圍，**適用所有帳號**（含一般會員）；只影響之後設定的密碼。
- ppm 的 `class-special` 列出同一組字元[S3]，直接寫原字元、不需逸出。
- 密碼仍可包含其他字元，只是不計入「特殊符號」。
- `password-policy.md`、OpenAPI 說明與 BDD 一併更新。

### 7.1 ACL

```
add_content_acl on      # cn=config 對應 olcAddContentAcl: TRUE
to attrs=pwdHistory,pwdPolicySubentry
  by * none
to dn.subtree="ou=people,<base>" attrs=userPassword
  by dn.exact="cn=identity-api,ou=services,<base>" =w
  by self =xw
  by anonymous auth
  by * none
to attrs=userPassword
  by anonymous auth
  by * none
to dn.subtree="ou=people,<base>" attrs=pwdReset,pwdEndTime
  by dn.exact="cn=identity-api,ou=services,<base>" write
  by * none
to dn.subtree="ou=people,<base>"
  by dn.exact="cn=identity-api,ou=services,<base>" write
  by * none
to * by * none
```

兩條禁止規則與 `add_content_acl` 的原因：

- `pwdHistory` 若落到 `ou=people` 的 `write`（含讀取），服務帳號讀得到舊密碼雜湊。
- `pwdPolicySubentry` 若可寫，服務帳號可替員工指派寬鬆政策，繞過品質與歷史檢查。
- OpenLDAP 新增條目時預設不檢查屬性 ACL；沒開 `add_content_acl` 時仍可在新增時帶入 `pwdPolicySubentry`。

實作另在最前面加一條維運規則：容器內 root 經 `ldapi:///` ＋ SASL EXTERNAL 得 `manage`。ACL 語法見[S5]。

## 8. 故障行為

| 情況 | 行為 |
|---|---|
| LDAP 連不上／逾時／TLS 失敗／服務帳號密碼錯 | 員工帳號的登入、敏感操作、改密碼，以及持權杖的到期重設回 `503 …/errors/directory-unavailable`；不計失敗、不寫登入失敗稽核，記錯誤日誌 |
| 同上，資料庫帳號 | 完全不受影響 |
| 同上，已登入的 LDAP 帳號 | Session、授權碼、換票照常（到期用鏡像值） |
| 第二步（2FA）| 不需 LDAP，照常 |
| 後台 LDAP 操作 | 503，資料庫不變更；LDAP 寫入結果未知時（逾時或連線中斷）由定期比對收斂（停用與改 Email 除外：資料庫先生效，LDAP 事後補寫） |
| 稽核表無法寫入 | 密碼異動與啟用 503，LDAP 不動 |
| 登入／重新輸入密碼同步平台外密碼異動時稽核無法寫入 | 回 `503 …/errors/audit-not-ready`，鏡像、戳記、Session／Token 撤銷一併回滾 |

- `LoginGuard` 在持有帳號列鎖與資料庫交易時呼叫 LDAP，故障時每個請求最多占住連線 `Ldap__TimeoutSeconds`——**前提是應用程式對整個 LDAP 操作自設期限**：bind 之後停止回應時，函式庫的逾時不可靠（§4.1）。LDAP 帳號數量少、有 IP 限流，暫不加斷路器。
- 已接受故障時回 503，外部可藉此得知某 Email 是員工帳號。忘記密碼端點不受影響（§5.6）。

## 9. 平台外的 LDAP 變更

兩者都做：

1. **限定只能從後台操作**：不開 port；不設 rootdn 密碼，維運走容器內 `ldapi`；服務帳號只給 §7.1 的權限。
2. **定期比對**（identity-api 背景工作，每 5 分鐘）：

| 差異 | 處置 |
|---|---|
| `pwdChangedTime` 比鏡像新 | 撤銷該會員 Session／Token、輪替戳記、更新鏡像、稽核 `ldap.drift`（每次新的 `pwdChangedTime` 都要寫入並輪替戳記；鏡像更新後，同一次變更不會重複記） |
| 條目不存在或 `entryUUID` 不符 | 撤銷、稽核；不自動停用、不自動重建（與 `Active` 但有 `pwdEndTime` 等持續性差異一樣，同一會員、同一原因 24 小時內只記一次，避免每 5 分鐘一筆） |
| 資料庫 `Suspended` 但無 `pwdEndTime` | 補寫 |
| 資料庫 `Active` 但有 `pwdEndTime` | 撤銷、稽核；不自動清除 |
| `mail` 與資料庫不符 | 以資料庫覆寫 |
| LDAP 有、資料庫沒有的條目 | 只記錄（孤兒） |

代價：平台外的變更最長 5 分鐘後才撤銷，且稽核查不到操作者。多實例時以 advisory lock 單一執行。

## 10. 遷移與回復

### 10.1 升版

1. 部署 openldap（拆單 1），identity-api 尚未使用。升版前查詢 `select lower(email) from members group by 1 having count(*) > 1`：現行索引區分大小寫，可能已有重複，須先人工處理，否則 Migration 失敗。並確認至少有一位 `Active` 的 `admin`（升版後唯一能管理管理員的人；初始設定只看有無 `super_admin`，不看狀態）：`select email, password_hash is null as no_password from members where role = 'admin' and status = 1`；沒有密碼者公告時請其先以「忘記密碼」設定密碼（否則無法啟用二階段驗證）。
2. Migration（identity-api）：加欄位（既有帳號一律 `database`）、Email 唯一索引改為 `lower(email)`、加 check constraint；`update members set role = 'super_admin' where role = 'admin'`，寫一筆稽核 `super_admin.migrate`（`audit_logs` 不存在的全新環境略過）。
3. identity-api 與 admin-api **必須同批部署**：admin-api 的授權 SQL 寫死 `role = 'admin'`，只升一邊會讓管理者全部 403。
4. 升版後 `super_admin` 首次使用管理功能前須啟用 2FA；**先公告**。舊 Access Token 的 `role=admin` 最長 15 分鐘。
5. 由 `super_admin` 為員工新建帳號。既有帳號維持原樣。

### 10.2 回復舊版

舊版把 `password_hash is null` 當無密碼會員（員工帳號可用 Email 驗證碼另設資料庫密碼），社群登入也會自動綁定已驗證的同 Email 帳號。回復前依序：

1. 停用所有 `auth_source = ldap` 的帳號（撤銷 Session）。舊版對停權會員拒絕社群登入。
2. LDAP 帳號的 `admin` 改為 `employee`；`super_admin` → `admin`。
3. 部署舊版。保留 check constraint：任何替員工帳號寫資料庫密碼的嘗試會失敗（舊版回 500）。以舊版映像實測**待驗證**。
4. LDAP volume 保留，不刪。

## 11. 安全考量

| 風險 | 對策 |
|---|---|
| 空密碼匿名 bind | §4：驗證前拒絕；伺服器另停用匿名／unauthenticated bind（§2.1 連線要求，已驗證） |
| LDAP injection | DN 只由會員 Id 組成；不用使用者輸入組 filter |
| 明文密碼 | 只走 LDAPS、驗證伺服器憑證；不寫日誌、稽核、例外訊息；`slapd` 日誌等級不含密碼 |
| 服務帳號外洩 | 等同可接管所有 LDAP 帳號，也可刪除重建條目清掉密碼歷史（`entryUUID` 會變，§9 可發現）。機密以環境變數／secret 注入、不進 Git；只能從內部網路使用 |
| `super_admin` 不依賴 LDAP | LDAP 故障或遭入侵仍可管理平台 |
| 到期自助重設只憑信箱 | 僅限到期且 `Active`；重設後仍須 2FA（若已啟用）。信箱被盜者可接管已到期且未啟用 2FA 的員工帳號 |
| 第三方自身 Session、離線驗證的資源伺服器 | 本平台無法立即終止（§5.10）；殘留風險 |
| Cookie 過期後切換帳號 | 撤不到舊身分的第三方 Token，最長到 Session 30 天上限。定案接受（§5.10） |
| 未驗證 Email 的到期重設 | Email 打錯且員工從未驗證時，該信箱持有者可在到期後重設（仍受 2FA 限制）。定案接受 |
| 臨時密碼長期有效 | `pwdReset` 帳號不受 `pwdMaxAge` 限制；首次登入前持有臨時密碼者可接管 |
| 一般帳號佔用員工 Email | 任何人可先註冊（或以社群建立）公司 Email。未驗證者由 `super_admin` 作廢（§5.12） |
| 帳號類型探測 | §5.11 |
| 舊流程替 LDAP 帳號建立第二條登入路徑 | SetPassword、社群自動綁定、社群發起綁定依 `auth_source` 拒絕；ForgotPassword／ResetPassword 僅依 §5.6 放行；check constraint 兜底；以 BDD 逐一覆蓋 |
| 時間差探測 | LDAP bind 與 PBKDF2 耗時不同，可能分辨帳號類型。殘留風險 |
| 100 次停用 | LDAP 帳號由 super_admin 重設解除（到期者自助重設亦解除） |
| 稽核 | 新增 `member.ldap_create`、`member.ldap_password_reset`、`member.disable`、`member.enable`、`super_admin.grant`、`super_admin.revoke`、`super_admin.migrate`、`member.email_change`、`member.email_void`、`ldap.drift`；`details` 含 `authSource`，不含密碼 |

## 12. 受影響位置

### 12.1 Email 全域唯一與員工帳號

| 主題 | 位置 | 變更 |
|---|---|---|
| 唯一索引 | `IdentityApiDbContext` | §3 |
| 依 Email 查找 | `MemberRepository.FindByEmailAsync`（區分大小寫，登入、註冊、變更 Email 使用） | 註冊與變更 Email 改不分大小寫；`FindByEmailIgnoreCaseAsync` 的多筆判斷在唯一索引後可簡化 |
| 登入 | `LoginHandler` | 查找不變；依 `auth_source` 分派 |
| 註冊、社群、忘記密碼、變更 Email、初始設定 | 各 Handler | §5.11 |
| 管理員指派／停用搜尋 | `AdministratorResponse` 只有 `IsAdministrator` | 加 `role`、`authSource` |
| 稽核顯示 | admin-web 只顯示 `actorMemberId`、`targetId` | 稽核查詢回傳 Email 與密碼來源；寫入的 `details` 加 `authSource` |
| 通知信 | `LoginGuard` 停用通知寫「請使用忘記密碼」 | 員工帳號改寫「請洽管理員」 |

### 12.2 identity-api 其他

| 檔案 | 變更 |
|---|---|
| `Entities/Member.cs`、`IdentityApiDbContext.cs`、`Migrations/` | §3、§10.1 |
| `Security/LoginGuard.cs` | verify 改非同步 |
| `Security/PasswordReentryGuard.cs` | 依 `auth_source` 分派；LDAP 不丟 `PasswordNotSetException`；到期先擋（§5.4） |
| `Security/PasswordChanger.cs` | LDAP 分支（不比對／寫資料庫歷史，§5.1 順序） |
| `Security/PasswordExpiryGuard.cs`、`Domain/PasswordPolicy.cs` | 到期判斷改看 `HasPassword`，否則 LDAP 帳號永不到期 |
| `Security/LoginGuardFilter.cs` | 503 `directory-unavailable` |
| `Security/AdministratorAccess.cs` | 「管理者」（`admin`、`super_admin`）與「僅 `super_admin`」兩個政策；2FA 要求 |
| `Security/SecurityAudit.cs` | 新動作 |
| `Validators/PasswordRuleExtensions.cs` | ASCII 標點（§7） |
| `ExpiredPasswordHandler.cs`、`ExpiredPasswordRequest` 與其 Validator | `currentPassword` |
| `LoginTwoFactorHandler.cs` | 第二步後的 `pwdReset` 判斷 |
| `ChangePasswordHandler.cs` | 傳入目前密碼給本人身分 exop |
| `SetPasswordHandler.cs` | LDAP 帳號拒絕 |
| `SocialIdentityHandler.cs`、`SocialIdentitiesController.cs`、`ExternalAuthController.cs` | LDAP 帳號禁止綁定；`hasPassword` 回 true |
| `TwoFactorHandler.cs` | `super_admin` 不可解除最後一種 |
| `AdministratorHandler.cs`、`AdministratorsController.cs`、`AdministratorContracts.cs` | 僅 `super_admin`；新增 `super_admin` 指派與降級；撤銷後角色依來源 |
| `FirstAdminSetupHandler.cs`、`Program.cs`（啟動權杖判斷） | 改看有無 `super_admin`；建立／升級為 `super_admin` |
| `MemberController.cs`（`password/status`） | 用 `HasPassword` 判斷 |
| `Security/SessionCookie.cs` | 切換身分時撤銷舊 Session（§5.2） |
| OAuth 端點與 Session | §5.10 |
| `SocialLoginHandler.cs`、`RegisterMemberHandler.cs`、`ForgotPasswordHandler.cs`、`ResetPasswordHandler.cs` | §5.6、§5.11 |
| `OAuth/IMemberDirectory.cs`、`DatabaseMemberDirectory.cs`、`UserInfoController.cs` | `account_type` |
| `VerifyEmailHandler.cs`、`VerificationTokenPurpose`、`EmailChangeHandler.cs` | §5.9 |
| `AuthorizationController.cs`、`ConsentController.cs`、`TokenController.cs` | §6.1。`role` claim 會出現 `super_admin`、`employee` |
| `MemberHealthChecks.cs`、`Program.cs`、`Dockerfile`、`IdentityApi.csproj` | DI、設定、`libldap2`、`System.DirectoryServices.Protocols` |
| 新增 | `Directory/`（介面與實作）、員工帳號管理、會員停權、定期比對 Worker |

### 12.3 其他

| 位置 | 變更 |
|---|---|
| `admin-api/AuthPolicies.cs` | 接受 `admin`、`super_admin`；`super_admin` 要求 2FA（SQL） |
| `admin-api/Services/ApplicationStatusService.cs`、`apps/auth-shared` | §5.8 |
| `admin-api` 稽核查詢 | 回傳 Email 與密碼來源 |
| `admin-web` | 角色顯示、會員停權頁（`admin` 可用）、只有 `super_admin` 看到管理員頁與員工帳號操作、臨時密碼一次顯示、稽核動作篩選、2FA 引導；`nginx.conf`、Vite 代理新路徑 |
| `member-web` | 登入頁到期提示文字、首次改密碼表單加目前密碼、員工帳號隱藏社群綁定與變更 Email、Email 驗證提示、`two-factor-required` 導向、503 訊息 |
| `docker-compose*.yml`、`tools/openldap/` | §2.1（e2e 另需獨立 volume） |
| `docs/specs/identity-api-v1.yaml`、`admin-api-v1.yaml` | API First：新端點、新錯誤、角色值 |
| `docs/specs/admin-management.md`、`first-admin-setup.md`、`password-policy.md`、`login-backoff.md`、`social-login-spec.md` | 補員工帳號與 `super_admin` 差異 |
| `GLOSSARY.md`、`docs/state-machines.md` 與產圖腳本、`docs/specs/api-scenarios.md` | `Member` 定義（目前假設一個自然人一筆、Email 識別）、新詞（Super Administrator、Employee、Authentication Source）、停權狀態與角色狀態 |
| `tests/`、`e2e/` | Testcontainers 加 OpenLDAP（同一自建映像）；測試主機需有 `libldap`；管理員情境改角色 |

## 13. 待確認事項

無。標「**預設**」者是未經詢問的作法；標「**待驗證**」者拆單 1 應驗的項目結果見 §14。

## 14. 後續拆單

| 順序 | 內容 | 前置 |
|---|---|---|
| 1 | OpenLDAP 映像、compose、TLS、ppolicy／ppm、ACL；.NET on Linux PoC（下列） | — |
| 2 | ASCII 標點密碼規則（獨立小單） | — |
| 3 | `super_admin`／`employee` 角色、遷移、強制 2FA | — |
| 4 | 會員停權與連帶斷路（資料庫帳號部分，不依賴 LDAP） | 3 |
| 7 | 第三方 Token 綁定 Session（§5.10，不依賴 LDAP，可最先做） | — |
| 5 | `auth_source`、Email 唯一索引、LDAP 登入與改密碼、到期自助重設、故障行為、社群與註冊的員工 Email 防護、單一登入、員工 Email 驗證與 `account_type` | 1、3、7 |
| 6 | 建立員工帳號、LDAP 重設、員工停用同步、改員工 Email、作廢佔用的 Email（§5.12）、定期比對 | 4、5 |

每單依專案規範：OpenAPI → BDD → 審核 → 實作。

**拆單 1 必驗清單**

1. §7.1 ACL：服務帳號讀不到密碼屬性；重設與自助重設時品質／歷史仍生效。
2. `pwdReset` 帳號可 bind、可做 exop、其他操作被拒、改完後清除。
3. 到期且寬限 0 時 bind 失敗；服務帳號 Modify 到期條目後可 bind、不帶 `pwdReset`。
4. `ppm` 四類字元與 32 個 ASCII 標點、128 個字（含多位元組字元）。
5. 歷史：目前＋前 3 次被擋，第 4 次前可用。
6. `pwdEndTime` 在 `pwdLockout=FALSE` 下擋 bind。
7. .NET：LDAPS 憑證驗證、exop 編碼、錯誤碼與訊息、逾時、併發、回應控制項可否取得。
8. 匿名／空密碼 bind 被拒。
9. `slapcat` 備份還原後 `entryUUID` 不變。

**驗證結果**（#120；slapd 2.6.10、Debian trixie，`System.DirectoryServices.Protocols` 10.0.0；情境在 `tests/IdentityApi.Tests/Features/Directory/`）

| # | 結果 | 說明 |
|---|---|---|
| 1 | 通過 | §7.1 草案原版有漏洞（`pwdHistory` 可讀、`pwdPolicySubentry` 可寫），改為現行 §7.1 後通過。以 `cn=config` 驗證 |
| 2 | 通過 | 改密碼前查詢回 `insufficientAccessRights` (50) |
| 3 | 通過 | 到期以維運身分回填 `pwdChangedTime`（`-e relax`）模擬，未實際等 180 天 |
| 4 | 通過 | 長度單位是 byte（512 接受、513 拒絕） |
| 5 | 通過 | 改成目前密碼的訊息與歷史密碼不同；控制項錯誤碼同為 8 |
| 6 | 通過 | |
| 7 憑證、exop、錯誤碼、併發 | 通過 | 併發需 `LDAP_OPT_RESTART`（§4.1） |
| 7 逾時（連不上、連線／TLS 階段） | 通過（替代方案） | `Timeout` 對 bind 無效；連線與 TLS 階段改由 `LDAPNETWORK_TIMEOUT=3`（實測 3.08 秒失敗），等待 bind 回應見 §4.1 |
| 7 逾時（連線後停止回應） | **不通過**（替代方案） | bind 之後的操作函式庫逾時不可靠；應用程式自訂期限（實測 3.0 秒） |
| 7 回應控制項 | 部分可取得 | `Bind()` 拿不到（到期只回 49）；Password Modify 被拒時拿得到 |
| 8 | 通過 | 匿名、空密碼、未 bind 查詢、低 SSF 的 simple bind 都被拒 |
| 9 | 通過 | `entryUUID`、`pwdChangedTime`、`pwdReset`、密碼與歷史不變 |

## 15. 出處

查閱日 2026-12-24；OpenLDAP 取 `OPENLDAP_REL_ENG_2_6` 分支，.NET 取 `release/10.0`。

| 代號 | 來源 |
|---|---|
| S1 | [slapo-ppolicy(5)](https://git.openldap.org/openldap/openldap/-/blob/OPENLDAP_REL_ENG_2_6/doc/man/man5/slapo-ppolicy.5) |
| S2 | [ppolicy.c](https://git.openldap.org/openldap/openldap/-/blob/OPENLDAP_REL_ENG_2_6/servers/slapd/overlays/ppolicy.c)（`ppolicy_bind_response`、`ppolicy_modify`、`ppolicy_add`、`account_locked`） |
| S3 | [ppm.md](https://git.openldap.org/openldap/openldap/-/blob/OPENLDAP_REL_ENG_2_6/contrib/slapd-modules/ppm/ppm.md) |
| S4 | [Admin Guide：Overlays（Password Policies）](https://www.openldap.org/doc/admin26/overlays.html) |
| S5 | [slapd.access(5)](https://git.openldap.org/openldap/openldap/-/blob/OPENLDAP_REL_ENG_2_6/doc/man/man5/slapd.access.5) |
| S7 | [Admin Guide：TLS](https://www.openldap.org/doc/admin26/tls.html) |
| S8 | [Debian trixie slapd-contrib 檔案清單](https://packages.debian.org/trixie/amd64/slapd-contrib/filelist) |
| S9 | [bookworm](https://packages.debian.org/bookworm/amd64/slapd-contrib/filelist)、[Ubuntu noble](https://packages.ubuntu.com/noble/amd64/slapd-contrib/filelist) 檔案清單 |
| S10 | [RFC 4513 §5.1.2](https://www.rfc-editor.org/rfc/rfc4513.html#section-5.1.2) |
| S11 | [RFC 3062](https://www.rfc-editor.org/rfc/rfc3062.html) |
| S12 | [Interop.Ldap.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/Common/src/Interop/Linux/OpenLdap/Interop.Ldap.cs) |
| S13 | [LdapConnection.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/System.DirectoryServices.Protocols/src/System/DirectoryServices/Protocols/ldap/LdapConnection.cs)、[LdapConnection.Linux.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/System.DirectoryServices.Protocols/src/System/DirectoryServices/Protocols/ldap/LdapConnection.Linux.cs) |
| S14 | [DirectoryControl.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/System.DirectoryServices.Protocols/src/System/DirectoryServices/Protocols/common/DirectoryControl.cs) |
| S15 | [LdapSessionOptions.Linux.cs](https://github.com/dotnet/runtime/blob/release/10.0/src/libraries/System.DirectoryServices.Protocols/src/System/DirectoryServices/Protocols/ldap/LdapSessionOptions.Linux.cs) |
- [S16] OpenIddict `OpenIddictServerOptions.DisableSlidingRefreshTokenExpiration`（預設 false；本專案未設定）：<https://github.com/openiddict/openiddict-core/blob/dev/src/OpenIddict.Server/OpenIddictServerOptions.cs>
- [S17] `TokenValidationParameters.DefaultClockSkew` = 300 秒：<https://github.com/AzureAD/azure-activedirectory-identitymodel-extensions-for-dotnet/blob/dev/src/Microsoft.IdentityModel.Tokens/TokenValidationParameters.cs>
