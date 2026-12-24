# 功能規格書：整合 OpenLDAP（員工／管理員帳號）與 `super_admin` 角色（#119）

狀態：**草案**。決策見 [ADR-0017](../adr/0017-openldap-for-staff-accounts-and-super-admin.md)（提議）。
本文只做設計，未實作、未做 PoC。標「**待確認 Cn**」者見 [§13](#13-待確認事項)，定案前不可實作相關部分；標「**預設**」者是未經詢問、本文自行填上的作法；標「**待驗證**」者須由拆單 1 驗證。出處代號 `[S n]` 見 [§15](#15-出處)。

## 1. 範圍與已定案

依 [#119](https://github.com/yaochangyu/auth-platform/issues/119) 與 2026-12-24 的後續定案。後者與 #119 內文不同處以後者為準（#119 內文尚未更新）。

- 本平台自建 OpenLDAP（docker-compose，含資料 volume）。
- 密碼來源逐帳號指定（`members.auth_source`，LDAP 帳號另存 `entryUUID`）；**不做** LDAP 失敗改驗資料庫。
- LDAP **只給內部員工新建帳號**。不把任何既有帳號轉成 LDAP，也不做 LDAP 轉資料庫。
- 角色：`member`、`employee`（新增）、`admin`、`super_admin`（新增），存平台資料庫。
- `super_admin`：指派／撤銷管理員、新增與降級 `super_admin`（不可撤銷自己）、建立 LDAP 帳號、重設 LDAP 密碼；也可做 `admin` 的應用審核與稽核查詢；一律資料庫來源；強制 2FA。
- `admin` 與 `super_admin` 可停用非管理員（員工與一般會員）。**會員停權是新功能**。
- 同一 Email 可同時有「一般帳號（資料庫）」與「員工帳號（LDAP）」。登入頁分兩個入口：一般入口只查資料庫、員工入口只查 LDAP。忘記密碼與社群登入沿用一般帳號。
- 臨時密碼在畫面顯示一次；首次登入須改密碼。
- LDAP 保留 `pwdMaxAge`、寬限登入 0。到期者走重設密碼流程，**僅到期時**開放 Email 自助重設，其他忘記密碼由 `super_admin` 重設。
- LDAP 帳號不支援社群登入。
- 特殊符號統一為 ASCII 標點。
- LDAP 故障時回 503（接受外部可能藉此分辨）。
- 退避、稽核、Session、2FA 留在應用程式；`pwdLockout` 關閉。
- **預設**：LDAP 員工被指派為 `admin` 後撤銷時，回到 `employee`。

## 2. 架構

```
瀏覽器／App ──> identity-api ──LDAPS──> openldap（不對外開 port，volume：ldap-data、ldap-config）
                    │
                    └──> PostgreSQL（會員、角色、auth_source、Session、稽核）
admin-api ──> PostgreSQL（不連 LDAP）
developer-api（不受影響：不使用 role，也不驗密碼）
```

- **只有 identity-api 連 LDAP**。LDAP 帳號的建立、重設與所有帳號的停用 API 都放 identity-api（管理後台以 nginx 同源代理，比照 #111 的 `/api/v1/admin/administrators`）。
- **資料庫是帳號、角色、狀態的權威**；LDAP 只是密碼與密碼政策的儲存處。
- 既有 Session、授權碼、Refresh Token 流程不讀 LDAP；LDAP 故障不影響已登入者。

### 2.1 部署

| 項目 | 作法 |
|---|---|
| 映像 | 自建（`tools/openldap/`）：Debian trixie 的 `slapd` ＋ `slapd-contrib`。trixie 的 `slapd-contrib` 含 `ppm.so`[S8]；bookworm 與 Ubuntu noble 的檔案清單未見 ppm[S9]。不依賴第三方預建映像 |
| 網路 | 只在 compose 內部網路，不設 `ports:` |
| TLS | LDAPS（636）。自建 CA，伺服器憑證主機名為服務名；私鑰不進 Git。憑證設定見[S7]；以 `olcSecurity` 要求 TLS（**待驗證**實際值） |
| identity-api | Dockerfile 加裝 `libldap2`：`mcr.microsoft.com/dotnet/aspnet:10.0` 是 Ubuntu 24.04，未內含（2026-12-24 實際執行映像確認，套件庫候選版本 2.6.10） |
| 啟動相依 | identity-api **不可** `depends_on: openldap: service_healthy`：LDAP 掛掉時服務仍要能啟動、資料庫帳號仍要能登入 |
| 健康檢查 | `/health` 增加 LDAP 項目，失敗回 `Degraded`（HTTP 200），不可 `Unhealthy` |
| 設定 | `Ldap__Url`、`Ldap__BaseDn`、`Ldap__ServiceDn`、`Ldap__ServicePassword`（機密）、`Ldap__TimeoutSeconds`（預設 3）。未設定 `Ldap__Url` 時，LDAP 帳號一律回 503、LDAP 管理端點回 503 |
| 備份 | `slapcat` 匯出（保留 `entryUUID`），與 PostgreSQL 備份同時間點。還原程序**待驗證** |

### 2.2 目錄結構

```
dc=auth,dc=1111,dc=com.tw
├─ ou=people     uid=<members.id>   objectClass: inetOrgPerson
├─ ou=services   cn=identity-api    （受限的服務帳號）
└─ ou=policies   cn=default         objectClass: pwdPolicy, pwdPolicyChecker
```

`uid` 用會員 Id：Email 變更不必改 DN，DN 不含任何使用者輸入（無 LDAP injection 面）。`mail`、`cn` 只供辨識，登入查找一律走資料庫（員工入口以 `auth_source = ldap` 篩選）。

## 3. 資料模型

| 欄位／條件 | 說明 |
|---|---|
| `members.auth_source` | `text not null default 'database'`，值 `database`／`ldap`；建立後不可變更 |
| `members.ldap_entry_uuid` | `uuid null`，唯一（過濾索引 `is not null`） |
| 唯一索引 | 現行 `(email)` 改為 `(email, auth_source)`；另加 `lower(email) where auth_source = 'ldap'`，避免員工帳號出現僅大小寫不同的重複 |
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
| 連線 | 本人 bind 每次開新連線、用完即關，不入池；`ProtocolVersion = 3`、`AuthType.Basic`、LDAPS |
| 比對成功後 | bind 成功後用服務帳號讀 `entryUUID`（須與資料庫相符，否則拒絕並記 `ldap.drift`）、`pwdReset`、`pwdChangedTime` |
| 改自己密碼 | 以本人身分 bind，再送 Password Modify extended operation（RFC 3062）[S11]，經 TLS 送明文由 LDAP 雜湊。`pwdReset` 狀態的連線也允許此操作[S2] |
| super_admin 重設 | 服務帳號以單一 Modify 同時寫 `userPassword`（明文）與 `pwdReset: TRUE`，需 `ppolicy_hash_cleartext`[S1] |
| 到期自助重設 | 服務帳號 Modify 只寫 `userPassword`，不帶 `pwdReset`。非 `manage` 身分修改時 ppolicy 不會自動加 `pwdReset`[S2]（**待驗證**） |
| 不用 rootdn | rootdn 不受部分政策限制（例如歷史比對）[S1]。**`manage` 權限同樣會略過品質與歷史檢查**[S2]，服務帳號對 `userPassword` 只給 `=w`，不可給 `manage` |

### 4.1 .NET on Linux

- `System.DirectoryServices.Protocols` 在 Linux 呼叫 `libldap.so.2`，找不到時退回 2.6／2.5／2.4 版本名[S12]。
- `SecureSocketLayer = true` 時使用 `ldaps://`[S13]。
- **密碼政策回應控制項**：函式庫沒有內建的 password policy 控制項型別[S14]。依原始碼推斷 `Bind()` 回傳 `void`、拿不到回應控制項[S13]（**待驗證**）。
- 本設計**不依賴該控制項**：`pwdReset`、`pwdChangedTime` 直接讀屬性；改密碼被拒時以 result code（`constraintViolation`）區分政策違反。要分辨「沿用舊密碼」與「強度不足」只能靠 `errorMessage` 文字（`Password is in history of old passwords` 等[S2]）或自行解析控制項；**待驗證**，建議先比對文字並以整合測試固定映像版本。
- CA 信任方式（系統 CA store、`ldap.conf` 的 `TLS_CACERT`、或 `TrustedCertificatesDirectory` ＋ `StartNewTlsSessionContext`[S15]）**待驗證**。不可停用憑證驗證。

## 5. 流程

管理操作都要求 Bearer ＋ `sid`（比照 #111）並重新輸入自己的密碼（`PasswordReentryGuard`）。

### 5.1 兩邊寫入的順序

LDAP 與 PostgreSQL 沒有共同交易。密碼異動一律：

1. 開資料庫交易，寫完 Session 撤銷、戳記、稽核等（未提交）。稽核寫不進去 → 503，**LDAP 不動**（維持 #113 D4）。
2. 呼叫 LDAP。失敗 → 回復交易。
3. 提交。

殘留情況：LDAP 成功但提交失敗（或 LDAP 逾時但實際已寫入）。此時密碼已換、Session 未撤銷、沒有稽核。由定期比對（§9）發現 `pwdChangedTime` 與鏡像不符後補撤銷並記 `ldap.drift`。

### 5.2 登入：兩個入口

`POST /auth/login` 加欄位 `accountType`：`general`（預設，相容舊呼叫端）或 `employee`。同一路徑，因此兩個入口共用 IP 限流額度。

| 入口 | 查找範圍 | 其他 |
|---|---|---|
| 一般 | `auth_source = database`（含資料庫來源的 `admin`、`super_admin`） | Email 或已驗證手機；有社群登入 |
| 員工 | `auth_source = ldap` | Email 或已驗證手機（**預設**；手機限制見 C3）；沒有社群登入按鈕 |

member-web 的登入頁提供兩個入口；admin-web、developer-web 經 OAuth 導到同一頁，`returnUrl` 在兩入口間保留。

順序：依入口查會員 → `LoginGuard`（停用 → 退避 → 比對）→ `Pending`／停權 → 第二因子 → `pwdReset` 或到期 → 建立 Session。

- 員工入口查無帳號時，仍對不存在的 DN 做一次假 bind：LDAP 故障時任何輸入都回 503，耗時也較接近。
- `pwdReset`：回 `403 password-expired` ＋ `changeToken`，`details.trigger = "reset"`，畫面為「請設定新密碼」。
- 停用中的員工帳號 bind 會失敗，回一般的 `401 invalid-credentials` 並計失敗（不像資料庫帳號回 `403 member-suspended`）。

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
| 員工入口登入 | 應用程式分不出「到期」與「密碼錯」（見 §4.1 回應控制項），回一般的 `401` 並計失敗。**不可**未驗密碼就回「已到期」。員工登入頁固定顯示「超過 180 天未變更密碼者，請使用『密碼到期重設』」 |
| 到期前 14 天 | 沿用 #113：應用程式以鏡像值提示 |
| 既有 Session | `PasswordExpiryGuard` 照 #113 限制；`/password-expired` 頁對 LDAP 帳號改為「寄送重設信」 |
| 敏感操作重新輸入密碼 | `PasswordReentryGuard` 先看鏡像，已到期回 `403 password-expired`，不 bind、不計失敗。因此「登出所有裝置」要先重設密碼（單一裝置登出不受影響） |

臨時密碼（`pwdReset = TRUE`）不受 `pwdMaxAge` 限制[S2]，沒用過也不會自己失效。

### 5.5 建立員工帳號（super_admin）

1. 輸入 Email、顯示名稱。**只有**已存在同 Email 的員工帳號才回 409；一般帳號可同 Email。
2. 產生臨時密碼（符合政策的亂數）。
3. LDAP 新增條目（`userPassword`、`pwdReset: TRUE`），取得 `entryUUID`。
4. 資料庫交易：新增會員（`Active`、`role = employee`、`auth_source = ldap`；`EmailVerifiedAt` 見 C2）＋稽核 `member.ldap_create`。
5. 第 4 步失敗 → 刪除剛建立的 LDAP 條目；刪除也失敗則由定期比對列為孤兒。
6. 臨時密碼在回應畫面顯示一次，不落資料庫、日誌、稽核、信件；回應加 `Cache-Control: no-store`。關掉畫面後只能重設。

不能把既有帳號轉成員工帳號。

### 5.6 重設密碼

**super_admin 重設**（對象須為 `auth_source = ldap`，任何時候皆可）：

1. §5.1：撤銷全部 Session、信任裝置、戳記、未用權杖、清登入停用與退避、稽核 `member.ldap_password_reset`、通知信（不含密碼）。
2. 服務帳號 Modify（`userPassword` ＋ `pwdReset: TRUE`），臨時密碼顯示一次。
3. 停用中的帳號可重設但不因此啟用。

**到期自助重設**（Email）：

1. 員工登入頁的「密碼到期重設」呼叫 `POST /auth/forgot-password`，帶 `accountType: "employee"`。一般的「忘記密碼」不帶，只處理一般帳號。
2. 回應與耗時不因帳號是否存在、是否到期而不同。LDAP 故障時一律 503。
3. 帳號 `Active` 且符合 §5.4 條件（讀 LDAP 現值）→ 寄 15 分鐘單次權杖。帳號存在但不符合 → 寄「請洽管理員重設」，不發權杖。
4. `POST /auth/reset-password` 用權杖時**再檢查一次**條件（期間可能已被 super_admin 重設或停用），不符視同權杖無效。
5. §5.1 順序寫入新密碼（不帶 `pwdReset`）；撤銷全部 Session、清登入停用與退避（同現行重設）。不直接登入，仍須經員工入口與 2FA。

品質與歷史（目前＋前 3 次）照常由 ppolicy 檢查。到期又累計 100 次停用的帳號，自助重設會一併解除停用。

### 5.7 停用／啟用（新功能）

現況**沒有**任何停權功能（沒有程式會把會員設為 `Suspended`，#111 明列不做）。

- 誰：`admin`、`super_admin`。對象：`member`、`employee`。對管理者的直接停用見 **C1**，定案前一律先撤銷管理員身分再停用。
- 只能停用 `Active` 帳號（避免 `Pending` 帳號經「停用再啟用」跳過 Email 驗證）。
- 端點：`GET /api/v1/admin/members?email=`、`POST /api/v1/admin/members/suspensions`、`POST /api/v1/admin/members/reinstatements`（路徑不含會員 Id，理由同 #111）。
- 停用（兩種來源相同）：`Suspended`、輪替戳記、撤銷 Session／授權／Token／信任裝置／未用權杖、稽核 `member.disable`、通知信。
- 員工帳號：資料庫提交後再寫 LDAP `pwdEndTime`。LDAP 失敗時登入已被資料庫擋下，回應標示「目錄尚未同步」，由定期比對補寫。啟用時反過來：先清 `pwdEndTime`，成功才改資料庫。
- **不可用 `pwdAccountLockedTime`**：它只在 `pwdLockout = TRUE` 時生效[S1]。`pwdEndTime` 不受此限[S2]。
- 停用不影響該會員建立的開發者應用程式與 API Key（**C5**）。developer-api 只驗 JWT，已發出的 Access Token 最長 15 分鐘仍有效。

## 6. 角色與權限

| 功能 | member | employee | admin | super_admin |
|---|:-:|:-:|:-:|:-:|
| 會員中心、開發者後台（擁有者隔離不變） | ✔ | ✔ | ✔ | ✔ |
| 應用審核／斷路、稽核查詢 | ✘ | ✘ | ✔ | ✔ |
| 停用／啟用 `member`、`employee` | ✘ | ✘ | ✔ | ✔ |
| 指派／撤銷 `admin` | ✘ | ✘ | ✘ | ✔ |
| 新增／降級 `super_admin`（不可降級自己） | ✘ | ✘ | ✘ | ✔ |
| 建立員工帳號、重設 LDAP 密碼 | ✘ | ✘ | ✘ | ✔ |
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

（`cn=config` 屬性名稱**待驗證**；語意見[S1][S4]。）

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

`ppm` 的 `pwdCheckModuleArg`（base64）：`minQuality 4`，`class-upperCase`、`class-lowerCase`、`class-digit`、`class-special` 各 `min=1`；`checkRDN 0`、`useCracklib 0`[S3]。

**特殊符號＝ASCII 標點**（32 個：U+0021–002F、003A–0040、005B–0060、007B–007E；不含空白、中文、全形）。

- 應用程式 `MustBeStrongPassword` 的 `[^A-Za-z0-9]` 改為只比對上列範圍，**適用所有帳號**（含一般會員）；只影響之後設定的密碼。
- ppm 的 `class-special` 列出同一組字元[S3]（逸出寫法**待驗證**）。
- 密碼仍可包含其他字元，只是不計入「特殊符號」。
- `password-policy.md`、OpenAPI 說明與 BDD 一併更新。

### 7.1 ACL（草案，**待驗證**）

```
to attrs=userPassword
  by dn.exact="cn=identity-api,ou=services,<base>" =w
  by self =xw
  by anonymous auth
  by * none
to attrs=pwdReset,pwdEndTime
  by dn.exact="cn=identity-api,…" write
  by * none
to dn.subtree="ou=people,<base>"
  by dn.exact="cn=identity-api,…" write
  by * none
to * by * none
```

須驗證：服務帳號無法讀 `userPassword`／`pwdHistory`；`=w` 足以重設與新增；重設時品質檢查確實執行；本人 `=xw` 可完成 exop。ACL 語法見[S5]。

## 8. 故障行為

| 情況 | 行為 |
|---|---|
| LDAP 連不上／逾時／TLS 失敗／服務帳號密碼錯 | 員工入口（不論帳號是否存在）、到期自助重設、LDAP 帳號的敏感操作與改密碼回 `503 …/errors/directory-unavailable`；不計失敗、不寫登入失敗稽核，記錯誤日誌 |
| 同上，資料庫帳號 | 完全不受影響 |
| 同上，已登入的 LDAP 帳號 | Session、授權碼、換票照常（到期用鏡像值） |
| 第二步（2FA）| 不需 LDAP，照常 |
| 後台 LDAP 操作 | 503，不做任何變更（停用除外，見 §5.7） |
| 稽核表無法寫入 | 密碼異動 503，LDAP 不動 |

- `LoginGuard` 在持有帳號列鎖與資料庫交易時呼叫 LDAP，故障時每個請求最多占住連線 `Ldap__TimeoutSeconds`。LDAP 帳號數量少、有 IP 限流，暫不加斷路器。
- 已接受故障時回 503。員工入口對不存在的帳號也做假 bind 並回 503，因此外部無法藉此分辨帳號是否存在。

## 9. 平台外的 LDAP 變更

兩者都做：

1. **限定只能從後台操作**：不開 port；rootdn 密碼只供部署者維運；服務帳號只給 §7.1 的權限。
2. **定期比對**（identity-api 背景工作，每 5 分鐘）：

| 差異 | 處置 |
|---|---|
| `pwdChangedTime` 比鏡像新 | 撤銷該會員 Session／Token、輪替戳記、更新鏡像、稽核 `ldap.drift` |
| 條目不存在或 `entryUUID` 不符 | 撤銷、稽核；不自動停用、不自動重建 |
| 資料庫 `Suspended` 但無 `pwdEndTime` | 補寫 |
| 資料庫 `Active` 但有 `pwdEndTime` | 撤銷、稽核；不自動清除 |
| LDAP 有、資料庫沒有的條目 | 只記錄（孤兒） |

代價：平台外的變更最長 5 分鐘後才撤銷，且稽核查不到操作者。多實例時以 advisory lock 單一執行。

## 10. 遷移與回復

### 10.1 升版

1. 部署 openldap（拆單 1），identity-api 尚未使用。
2. Migration（identity-api）：加欄位（既有帳號一律 `database`）、換唯一索引、加 check constraint；`update members set role = 'super_admin' where role = 'admin'`，寫一筆稽核 `super_admin.migrate`（`audit_logs` 不存在的全新環境略過）。
3. identity-api 與 admin-api **必須同批部署**：admin-api 的授權 SQL 寫死 `role = 'admin'`，只升一邊會讓管理者全部 403。
4. 升版後 `super_admin` 首次使用管理功能前須啟用 2FA；**先公告**。舊 Access Token 的 `role=admin` 最長 15 分鐘。
5. 由 `super_admin` 為員工新建帳號。既有帳號維持原樣。

### 10.2 回復舊版

舊版有兩個問題：把 `password_hash is null` 當無密碼會員（員工帳號可用 Email 驗證碼另設資料庫密碼）；假設 Email 唯一（同 Email 兩帳號時 `SingleOrDefault` 丟例外，該 Email 的登入與註冊回 500）。回復前依序：

1. 停用所有 `auth_source = ldap` 的帳號（撤銷 Session）。
2. 把這些帳號的 Email 改為 `<members.id>@ldap.invalid`（原值寫入稽核），解除重複。若要用 EF 的 `Down` 重建舊唯一索引，必須先做完此步。
3. LDAP 帳號的 `admin` 改為 `employee`；`super_admin` → `admin`。
4. 部署舊版。保留 check constraint：任何替員工帳號寫資料庫密碼的嘗試會失敗（舊版回 500）。以舊版映像實測**待驗證**。
5. LDAP volume 保留，不刪。

## 11. 安全考量

| 風險 | 對策 |
|---|---|
| 空密碼匿名 bind | §4：驗證前拒絕；伺服器另停用匿名／unauthenticated bind（**待驗證**設定） |
| LDAP injection | DN 只由會員 Id 組成；不用使用者輸入組 filter |
| 明文密碼 | 只走 LDAPS、驗證伺服器憑證；不寫日誌、稽核、例外訊息；`slapd` 日誌等級不含密碼 |
| 服務帳號外洩 | 等同可接管所有 LDAP 帳號。機密以環境變數／secret 注入、不進 Git；只能從內部網路使用 |
| `super_admin` 不依賴 LDAP | LDAP 故障或遭入侵仍可管理平台 |
| 到期自助重設只憑信箱 | 僅限到期且 `Active`；重設後仍須 2FA（若已啟用）。信箱被盜者可接管已到期且未啟用 2FA 的員工帳號 |
| 臨時密碼長期有效 | `pwdReset` 帳號不受 `pwdMaxAge` 限制；首次登入前持有臨時密碼者可接管 |
| 同 Email 兩帳號 | 見 §12.1；第三方以 Email 併帳會混淆兩個身分（C2） |
| 舊流程替 LDAP 帳號建立第二條登入路徑 | SetPassword、社群自動綁定、社群發起綁定依 `auth_source` 拒絕；ForgotPassword／ResetPassword 僅依 §5.6 放行；check constraint 兜底；以 BDD 逐一覆蓋 |
| 時間差探測 | LDAP bind 與 PBKDF2 耗時不同，可能分辨帳號類型。殘留風險 |
| 100 次停用 | LDAP 帳號由 super_admin 重設解除（到期者自助重設亦解除） |
| 稽核 | 新增 `member.ldap_create`、`member.ldap_password_reset`、`member.disable`、`member.enable`、`super_admin.grant`、`super_admin.revoke`、`super_admin.migrate`、`ldap.drift`；`details` 含 `authSource`，不含密碼 |

## 12. 受影響位置

### 12.1 同一 Email 兩帳號

| 主題 | 現況 | 變更 |
|---|---|---|
| 唯一索引 | `IdentityApiDbContext`：`(email)` 唯一 | §3 |
| 依 Email 查找 | `MemberRepository.FindByEmailAsync` 用 `SingleOrDefault`，重複即丟例外；`FindByEmailIgnoreCaseAsync` 多筆時可能回 null | 兩者與 `IMemberRepository` 都必填來源參數。`FindByPhoneAsync` 同樣加來源（登入用） |
| 登入 | `LoginHandler` | 依 `accountType`（§5.2） |
| 註冊 | `RegisterMemberHandler` | 只查資料庫帳號：已有員工帳號的 Email 仍可註冊一般帳號；`Pending` 重寄只針對資料庫帳號 |
| 社群補填 Email | `SocialSignupHandler.IsEmailTakenAsync` | 只查資料庫帳號 |
| 社群自動綁定 | `SocialLoginHandler` 以 Email 找出超過 1 筆就回 `link-required` | 查詢排除 LDAP 帳號。只有員工帳號的人用社群登入會**另建一般帳號** |
| 忘記密碼 | `ForgotPasswordHandler`；冷卻鍵是 Email 雜湊 | 依 `accountType` 查找；員工類型的冷卻鍵加前綴，兩帳號不互相擋。信件註明帳號類型 |
| 重設密碼 | 權杖綁會員 Id | 天然指向正確帳號；LDAP 走 §5.6 |
| 變更 Email | `EmailChangeHandler` 兩處 `FindByEmailAsync` | 只和**同來源**帳號比對重複（員工能否改 Email 見 C4） |
| 建立員工帳號 | 新功能 | 只和 LDAP 帳號比對重複 |
| 初始設定 | `FirstAdminSetupHandler` 不分大小寫找最早一筆 | 只查資料庫帳號 |
| 管理員指派／停用搜尋 | `AdministratorHandler.SearchAsync` 已回清單；`AdministratorResponse` 只有 `IsAdministrator` | 回應加 `role`、`authSource`，畫面顯示類型讓操作者挑對帳號；指派、撤銷一律用 `memberId`（現行） |
| 退避鍵 | 會員：`m:<id>`；不存在：`u:<識別字串雜湊>` | 會員鍵不變（兩帳號各自計數、各自 100 次）。不存在帳號的員工入口雜湊輸入加入口前綴，一般入口維持原格式（既有停用紀錄不失效）。否則兩入口共用不存在帳號的計數，可分辨另一入口有無帳號 |
| 稽核顯示 | admin-web 只顯示 `actorMemberId`、`targetId`；`admin.grant` 的 `details` 只有 Email | 稽核查詢回傳 Email ＋帳號類型（join `members`）；寫入的 `details` 加 `authSource` |
| 通知信 | 各處寄到 `member.Email`（`LoginGuard`、`LoginAttemptRecorder`、2FA、管理員指派等） | 兩帳號的信進同一信箱：內文註明帳號類型。`LoginGuard` 停用通知對員工帳號不可寫「請使用忘記密碼」 |
| OAuth `sub` | 會員 Id | 兩帳號是兩個 `sub`：授權同意、已連結應用程式、開發者應用程式與 API Key 各自獨立 |
| OAuth `email` claim | `UserInfoController`、ID Token 回 `email`、`email_verified` | 兩個 `sub` 會有相同 Email。以 Email 併帳的第三方會把兩者當同一人（**C2**）。`demo-hub` 僅顯示，不併帳 |
| Cookie／SSO | 一個瀏覽器一個 Session Cookie | 換入口登入會取代目前身分；靜默 SSO 拿到的是最後登入者 |
| 信任裝置 Cookie | 單一名稱 `trusted_device` | 員工入口改用另一個名稱，否則兩帳號互相覆蓋 |
| 手機 | 已驗證手機全域唯一 | 同一人的兩帳號只有一個能綁同一支號碼（**C3**） |
| 測試工具 | `e2e/support/db-helper.ts` 以 Email `UPDATE role` | 加 `auth_source` 條件 |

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
| `AuthorizationController.cs`、`ConsentController.cs`、`TokenController.cs` | §6.1。`role` claim 會出現 `super_admin`、`employee` |
| `MemberHealthChecks.cs`、`Program.cs`、`Dockerfile`、`IdentityApi.csproj` | DI、設定、`libldap2`、`System.DirectoryServices.Protocols` |
| 新增 | `Directory/`（介面與實作）、員工帳號管理、會員停權、定期比對 Worker |

### 12.3 其他

| 位置 | 變更 |
|---|---|
| `admin-api/AuthPolicies.cs` | 接受 `admin`、`super_admin`；`super_admin` 要求 2FA（SQL） |
| `admin-api` 稽核查詢 | 回傳 Email 與帳號類型 |
| `admin-web` | 角色顯示、會員停權頁（`admin` 可用）、只有 `super_admin` 看到管理員頁與員工帳號操作、臨時密碼一次顯示、稽核動作篩選、2FA 引導；`nginx.conf`、Vite 代理新路徑 |
| `member-web` | 兩個登入入口、到期重設入口與提示文字、首次改密碼表單加目前密碼、員工帳號隱藏社群綁定、`two-factor-required` 導向、503 訊息 |
| `docker-compose*.yml`、`tools/openldap/` | §2.1（e2e 另需獨立 volume） |
| `docs/specs/identity-api-v1.yaml`、`admin-api-v1.yaml` | API First：`accountType`、新端點、新錯誤、角色值 |
| `docs/specs/admin-management.md`、`first-admin-setup.md`、`password-policy.md`、`login-backoff.md`、`social-login-spec.md` | 補員工帳號與 `super_admin` 差異 |
| `CONTEXT.md`、`docs/state-machines.md` 與產圖腳本、`docs/specs/api-scenarios.md` | `Member` 定義（目前假設一個自然人一筆、Email 識別）、新詞（Super Administrator、Employee、Authentication Source）、停權狀態與角色狀態 |
| `tests/`、`e2e/` | Testcontainers 加 OpenLDAP（同一自建映像）；測試主機需有 `libldap`；管理員情境改角色 |

## 13. 待確認事項

定案之間沒有直接衝突；以下是定案未涵蓋、套用後會互相牽動的地方。

| # | 問題 | 選項（★建議） |
|---|---|---|
| C1 | 「`admin` 可停用非管理員，`super_admin` 亦可」未說 `super_admin` 能否直接停用 `admin`／`super_admin` | ★A. 不能，須先撤銷或降級<br>B. `super_admin` 可直接停用（不含自己） |
| C2 | 同 Email 兩帳號會讓第三方收到兩個 `sub`、相同 `email`。且員工帳號的 Email 由 `super_admin` 輸入、未經收信驗證，若標 `email_verified = true`，打錯 Email 會讓第三方誤併到他人 | ★A. 員工帳號 `email_verified = false`（首次登入另做 Email 驗證後才 true），並加 `account_type` claim<br>B. 維持 `true`，只加 `account_type`<br>C. 不處理 |
| C3 | 已驗證手機全域唯一，同一人兩帳號無法都綁同一支 | ★A. 維持全域唯一　B. 改為每個來源各自唯一 |
| C4 | 員工能否自行變更 Email（公司身分） | ★A. 不可，只能由 `super_admin` 改（需多一個管理操作）<br>B. 可，沿用現行流程 |
| C5 | 會員停權是否一併停用其開發者應用程式與 API Key | ★A. 本期不動，由管理者另行斷路<br>B. 停權連帶斷路 |

C2 若選 A，自助重設與通知信寄往未驗證的 Email；首次登入前不能依賴它。

## 14. 後續拆單

| 順序 | 內容 | 前置 |
|---|---|---|
| 1 | OpenLDAP 映像、compose、TLS、ppolicy／ppm、ACL；.NET on Linux PoC（下列） | — |
| 2 | ASCII 標點密碼規則（獨立小單） | — |
| 3 | `super_admin`／`employee` 角色、遷移、強制 2FA | — |
| 4 | 會員停權（資料庫帳號部分，不依賴 LDAP） | 3、C1、C5 |
| 5 | `auth_source`、唯一索引與 §12.1、兩個登入入口、LDAP 登入與改密碼、到期自助重設、故障行為 | 1、3、C2、C3、C4 |
| 6 | 建立員工帳號、LDAP 重設、員工停用同步、定期比對 | 4、5 |

每單依專案規範：OpenAPI → BDD → 審核 → 實作。

**拆單 1 必驗清單**

1. §7.1 ACL：服務帳號讀不到密碼屬性；重設與自助重設時品質／歷史仍生效。
2. `pwdReset` 帳號可 bind、可做 exop、其他操作被拒、改完後清除。
3. 到期且寬限 0 時 bind 失敗；服務帳號 Modify 到期條目後可 bind、不帶 `pwdReset`。
4. `ppm` 四類字元與 32 個 ASCII 標點、128 個多位元組字元。
5. 歷史：目前＋前 3 次被擋，第 4 次前可用。
6. `pwdEndTime` 在 `pwdLockout=FALSE` 下擋 bind。
7. .NET：LDAPS 憑證驗證、exop 編碼、錯誤碼與訊息、逾時、併發、回應控制項可否取得。
8. 匿名／空密碼 bind 被拒。
9. `slapcat` 備份還原後 `entryUUID` 不變。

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
