# 功能規格書：整合 OpenLDAP（員工／管理員帳號）與 `super_admin` 角色（#119）

狀態：**草案**。決策見 [ADR-0017](../adr/0017-openldap-for-staff-accounts-and-super-admin.md)（提議）。
本文只做設計，未實作、未做 PoC。標「**待決 Qn**」者見 [§13](#13-待決事項)，定案前不可實作相關部分；標「**待驗證**」者須由拆單 1 驗證。出處代號 `[S n]` 見 [§15](#15-出處)。

## 1. 範圍與已定案

已定案內容以 [#119](https://github.com/yaochangyu/auth-platform/issues/119) 為準，本文不改動。重點：

- 本平台自建 OpenLDAP（docker-compose，含資料 volume）。
- 密碼來源逐帳號指定（`members.auth_source`，LDAP 帳號另存 `entryUUID`）；**不做** LDAP 失敗改驗資料庫。
- 只有管理員／員工用 LDAP；角色仍存平台資料庫。
- 新增 `super_admin`（指派／撤銷管理員、建立與轉換 LDAP 帳號、重設 LDAP 密碼；一律資料庫來源；強制 2FA）。`admin` 做應用審核與稽核查詢。
- LDAP 帳號：不支援社群登入與 Email 自助重設；首次登入須改密碼。
- 退避、稽核、Session、2FA 留在應用程式；`pwdLockout` 關閉、寬限登入 0。

## 2. 架構

```
瀏覽器／App ──> identity-api ──LDAPS──> openldap（不對外開 port，volume：ldap-data、ldap-config）
                    │
                    └──> PostgreSQL（會員、角色、auth_source、Session、稽核）
admin-api ──> PostgreSQL（不連 LDAP）
developer-api（不受影響：不使用 role，也不驗密碼）
```

- **只有 identity-api 連 LDAP**。LDAP 帳號的建立、轉換、重設、停用 API 都放 identity-api（管理後台以 nginx 同源代理，比照 #111 的 `/api/v1/admin/administrators`）。
- **資料庫是帳號、角色、狀態的權威**；LDAP 只是密碼與密碼政策的儲存處。
- 既有 Session、授權碼、Refresh Token 流程不讀 LDAP；LDAP 故障不影響已登入者。

### 2.1 部署

| 項目 | 作法 |
|---|---|
| 映像 | 自建（`tools/openldap/`）：Debian trixie 的 `slapd` ＋ `slapd-contrib`。trixie 的 `slapd-contrib` 含 `ppm.so`[S8]；bookworm 與 Ubuntu noble 的檔案清單未見 ppm[S9]。不依賴第三方預建映像 |
| 網路 | 只在 compose 內部網路，不設 `ports:` |
| TLS | LDAPS（636）。自建 CA，伺服器憑證主機名為服務名；私鑰不進 Git。憑證設定見[S7]；以 `olcSecurity` 要求 TLS（**待驗證**實際值） |
| identity-api | Dockerfile 加裝 `libldap2`：`mcr.microsoft.com/dotnet/aspnet:10.0` 是 Ubuntu 24.04，未內含（2026-12-24 實際執行映像確認，套件庫候選版本 2.6.10） |
| 啟動相依 | identity-api **不可** `depends_on: openldap: service_healthy`：LDAP 掛掉時資料庫帳號仍要能啟動與登入 |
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

`uid` 用會員 Id：Email 變更不必改 DN，DN 不含任何使用者輸入（無 LDAP injection 面）。`mail`、`cn` 只供辨識，登入查找一律走資料庫。

## 3. 資料模型

| 欄位／條件 | 說明 |
|---|---|
| `members.auth_source` | `text not null default 'database'`，值 `database`／`ldap` |
| `members.ldap_entry_uuid` | `uuid null`，唯一（過濾索引 `is not null`） |
| check | `auth_source <> 'ldap' or (password_hash is null and ldap_entry_uuid is not null)` |
| check | `role <> 'super_admin' or auth_source = 'database'` |
| `members.role` | `member`／`admin`／`super_admin` |
| `members.password_changed_at` | 沿用。LDAP 帳號是 `pwdChangedTime` 的鏡像 |

- **`password_hash is null` 不再等於「沒有密碼」**。新增單一判斷 `HasPassword = auth_source == 'ldap' || password_hash 非空`，[§12](#12-受影響位置) 列出所有要改的地方。
- LDAP 帳號不寫 `password_histories`（歷史由 ppolicy 保存）。
- 到期狀態用鏡像值，`PasswordExpiryGuard` 不必每次請求查 LDAP。鏡像時機：建立／重設（寫當下時間）、每次密碼比對成功、改密碼成功、定期比對。`pwdChangedTime` 缺少時保留資料庫值。
  - 注意：ppolicy 只在 `pwdMaxAge` 或 `pwdMinAge` 有值時，於**新增**條目寫 `pwdChangedTime`；修改密碼則一律寫[S2]。建立時間因此由應用程式記錄。

## 4. 憑證驗證介面

```csharp
// 依 member.AuthSource 分派；沒有 fallback。
public interface ICredentialVerifier
{
    // 目錄無法使用時丟 DirectoryUnavailableException（→ 503），不可回 false。
    Task<bool> VerifyAsync(Member member, string password, CancellationToken ct);
}

public interface IDirectoryAccounts   // 只有 LDAP 帳號用
{
    Task<Guid> CreateAsync(Member member, string temporaryPassword, CancellationToken ct);   // 回 entryUUID
    Task ChangeOwnPasswordAsync(Member member, string current, string next, CancellationToken ct); // 本人身分
    Task ResetAsync(Member member, string temporaryPassword, CancellationToken ct);          // 服務帳號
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
| 重設 | 服務帳號以單一 Modify 同時寫 `userPassword`（明文）與 `pwdReset: TRUE`，需 `ppolicy_hash_cleartext`[S1] |
| 不用 rootdn | rootdn 不受部分政策限制（例如歷史比對）[S1]。**`manage` 權限同樣會略過品質與歷史檢查**[S2]，服務帳號對 `userPassword` 只給 `=w`，不可給 `manage` |

### 4.1 .NET on Linux

- `System.DirectoryServices.Protocols` 在 Linux 呼叫 `libldap.so.2`，找不到時退回 2.6／2.5／2.4 版本名[S12]。
- `SecureSocketLayer = true` 時使用 `ldaps://`[S13]。
- **密碼政策回應控制項**：函式庫沒有內建的 password policy 控制項型別[S14]。依原始碼推斷 `Bind()` 回傳 `void`、拿不到回應控制項[S13]（**待驗證**）。
- 本設計**不依賴該控制項**：`pwdReset`、`pwdChangedTime` 直接讀屬性；改密碼被拒時以 result code（`constraintViolation`）區分政策違反。要分辨「沿用舊密碼」與「強度不足」只能靠 `errorMessage` 文字（`Password is in history of old passwords` 等[S2]）或自行解析控制項；**待驗證**，建議先比對文字並以整合測試固定映像版本。
- CA 信任方式（系統 CA store、`ldap.conf` 的 `TLS_CACERT`、或 `TrustedCertificatesDirectory` ＋ `StartNewTlsSessionContext`[S15]）**待驗證**。不可停用憑證驗證。

## 5. 流程

所有 LDAP 管理操作都要求：`super_admin`、Bearer ＋ `sid`（比照 #111）、重新輸入自己的密碼（`PasswordReentryGuard`）。

### 5.1 兩邊寫入的順序

LDAP 與 PostgreSQL 沒有共同交易。密碼異動一律：

1. 開資料庫交易，寫完 Session 撤銷、戳記、稽核等（未提交）。稽核寫不進去 → 503，**LDAP 不動**（維持 #113 D4）。
2. 呼叫 LDAP。失敗 → 回復交易。
3. 提交。

殘留情況：LDAP 成功但提交失敗（或 LDAP 逾時但實際已寫入）。此時密碼已換、Session 未撤銷、沒有稽核。由定期比對（§9）發現 `pwdChangedTime` 與鏡像不符後補撤銷並記 `ldap.drift`。

### 5.2 登入

1. 依 Email／手機查會員（不變）。
2. `LoginGuard`：停用 → 退避 → 依 `auth_source` 比對。
3. `Pending`／停權 → 第二因子 → `pwdReset` 或到期 → 回 `403 password-expired` ＋ `changeToken`（沿用 #113 的流程）。
   - `pwdReset` 時 `details.trigger = "reset"`，畫面文字改為「首次登入／密碼已重設，請設定新密碼」。
4. 建立 Session（不變）。

停用中的 LDAP 帳號 bind 會失敗，回應是一般的 `401 invalid-credentials` 並計失敗（不像資料庫帳號回 `403 member-suspended`）。

### 5.3 改密碼

| 情境 | 作法 |
|---|---|
| 主動改密碼 `PUT /member/password` | `PasswordReentryGuard` → §5.1 → 本人身分 exop。撤銷其他 Session、清信任裝置、撤銷第三方 Token（同現行） |
| 首次登入／重設後／到期 `POST /auth/expired-password` | **LDAP 帳號須多帶 `currentPassword`**：本人身分改密碼需要舊密碼，伺服器不保存它。`changeToken` 仍必填（證明已過 2FA）。`currentPassword` 錯誤走 `LoginGuard` |

到期情境能否用本人身分 bind 取決於 **待決 Q1**。

### 5.4 後台建立 LDAP 帳號

1. 輸入 Email、顯示名稱。Email（不分大小寫）已有會員 → 409（改用轉換；一般會員能否轉換見 **待決 Q3**）。
2. 產生臨時密碼（符合政策的亂數）。
3. LDAP 新增條目（`userPassword`、`pwdReset: TRUE`），取得 `entryUUID`。
4. 資料庫交易：新增會員（`Active`、`EmailVerifiedAt = now`、`auth_source = ldap`、角色依 **待決 Q3**）＋稽核 `member.ldap_create`。
5. 第 4 步失敗 → 刪除剛建立的 LDAP 條目；刪除也失敗則由定期比對列為孤兒。
6. 臨時密碼交付方式見 **待決 Q5**。

### 5.5 既有資料庫 admin 轉 LDAP

前置：對象 `role = admin`、`Active`、`auth_source = database`（`super_admin` 回 409，須先降級）。不可轉自己。

1. 建 LDAP 條目（同 §5.4 第 2～3 步）。
2. 單一資料庫交易：`auth_source = ldap`、`ldap_entry_uuid`、`password_hash = null`、`password_changed_at = now`；刪除 `password_histories`；軟刪除全部 `external_identities`；輪替 Security Stamp、撤銷全部 Session 與信任裝置；作廢未用的 `PasswordReset`／`SetPassword`／`EmailChange`／`ExpiredPasswordChange`／`TwoFactorChallenge` 權杖；清登入停用與退避（`LoginGuard.ClearAsync`）；稽核 `member.ldap_convert`；通知信（不含密碼）。
3. 提交後撤銷第三方授權與 Token。
4. 第 2 步失敗 → 刪除 LDAP 條目。

2FA 設定保留。LDAP 的密碼歷史從轉換後重新累積，臨時密碼之後可改回轉換前的舊密碼（**待決 Q8**）。

### 5.6 super_admin 重設 LDAP 密碼

1. 對象須為 `auth_source = ldap`。
2. §5.1：撤銷全部 Session、信任裝置、戳記、未用權杖、清登入停用與退避、稽核 `member.ldap_password_reset`、通知信。
3. 服務帳號 Modify（`userPassword` ＋ `pwdReset: TRUE`）。
4. 停用中的帳號可重設但不因此啟用。

忘記密碼端點：LDAP 帳號的回應與耗時維持一致，**不發權杖**；建議改寄「請洽管理員重設」的信。`reset-password` 端點拿到屬於 LDAP 帳號的舊權杖 → 視同無效。

### 5.7 停用／啟用員工

現況**沒有**任何停權功能（沒有程式會把會員設為 `Suspended`，#111 明列不做），需新增。誰能操作見 **待決 Q4**。

- 停用：先資料庫（`Suspended`、戳記、撤銷 Session／Token／信任裝置／未用權杖、稽核 `member.disable`），提交後再寫 LDAP `pwdEndTime`。LDAP 失敗時登入已被資料庫擋下，回應標示「目錄尚未同步」，由定期比對補寫。
- 啟用：先清 LDAP `pwdEndTime`，成功才改資料庫。
- **不可用 `pwdAccountLockedTime`**：它只在 `pwdLockout = TRUE` 時生效[S1]。`pwdEndTime` 不受此限[S2]。
- 須遵守「至少一位啟用中的 `super_admin`」。

## 6. 角色與權限

| 功能 | member | admin | super_admin |
|---|:-:|:-:|:-:|
| 會員中心、開發者後台（擁有者隔離不變） | ✔ | ✔ | ✔ |
| 應用審核／斷路 | ✘ | ✔ | ✔（**待決 Q2**） |
| 稽核查詢 | ✘ | ✔ | ✔（**待決 Q2**） |
| 指派／撤銷 `admin` | ✘ | ✘ | ✔ |
| 指派／撤銷 `super_admin` | ✘ | ✘ | **待決 Q6** |
| 建立／轉換 LDAP 帳號、重設 LDAP 密碼 | ✘ | ✘ | ✔ |
| 停用／啟用員工 | ✘ | ✘ | **待決 Q4** |
| 密碼來源 | 資料庫（員工見 Q3） | 資料庫或 LDAP | 只能資料庫 |
| 2FA | 自選 | 自選 | 強制 |

- `admin` **失去**目前（#111）指派／撤銷管理員的能力。
- 「至少一位啟用中的 `super_admin`」：所有降級、停用操作在 `pg_advisory_xact_lock(hashtext('administrator-roles'))` 內重查，且不可對自己降級或停用。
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
| `pwdMaxAge`／`pwdExpireWarning` | **待決 Q1** | |

`ppm` 的 `pwdCheckModuleArg`（base64）：`minQuality 4`，`class-upperCase`、`class-lowerCase`、`class-digit`、`class-special` 各 `min=1`；`checkRDN 0`、`useCracklib 0`[S3]。

差異：應用程式把「非英數字」都算特殊符號（含空白、中文）；ppm 只認 `class-special` 列出的字元[S3]。應用程式檢查照舊先做，ppm 拒絕時回 `400` 驗證錯誤。建議兩邊對齊成同一份清單，或在 ppm 補上空白；中文無法窮舉（**待決 Q9**）。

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
| LDAP 連不上／逾時／TLS 失敗／服務帳號密碼錯 | LDAP 帳號：登入、敏感操作、改密碼回 `503 …/errors/directory-unavailable`；不計失敗、不寫登入失敗稽核，記錯誤日誌 |
| 同上，資料庫帳號 | 完全不受影響 |
| 同上，已登入的 LDAP 帳號 | Session、授權碼、換票照常（到期用鏡像值） |
| 第二步（2FA）| 不需 LDAP，照常 |
| 後台 LDAP 操作 | 503，不做任何變更（停用除外，見 §5.7） |
| 稽核表無法寫入 | 密碼異動 503，LDAP 不動 |

- `LoginGuard` 在持有帳號列鎖與資料庫交易時呼叫 LDAP，故障時每個請求最多占住連線 `Ldap__TimeoutSeconds`。LDAP 帳號數量少、有 IP 限流，暫不加斷路器。
- 503 只出現在 LDAP 帳號，故障期間可藉此分辨帳號存在且為員工，與 #112 的防探測原則衝突（**待決 Q7**）。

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
2. Migration（identity-api）：加欄位與 check constraint；`update members set role = 'super_admin' where role = 'admin'`，寫一筆稽核 `super_admin.migrate`（`audit_logs` 不存在的全新環境略過）。
3. identity-api 與 admin-api **必須同批部署**：admin-api 的授權 SQL 寫死 `role = 'admin'`，只升一邊會讓管理者全部 403。
4. 升版後 `super_admin` 首次使用管理功能前須啟用 2FA；**先公告**。舊 Access Token 的 `role=admin` 最長 15 分鐘。
5. 依需要逐一把帳號降為 `admin` 再轉 LDAP。

### 10.2 回復舊版

舊版程式把 `password_hash is null` 當成無密碼會員，會讓 LDAP 帳號用 Email 驗證碼自行設定資料庫密碼，且不認得 `super_admin`。§3 的 check constraint 若保留，這類寫入會直接失敗（舊版回 500）而不會產生第二組密碼，所以**回復時不要移除**。回復前依序：

1. 停用所有 `auth_source = ldap` 的帳號（撤銷 Session）。要讓某人改回資料庫密碼，須在同一敘述把 `auth_source` 改為 `database`、清掉 `ldap_entry_uuid`，再請本人走忘記密碼。
2. `super_admin` → `admin`。
3. 部署舊版（新欄位有預設值或可為空，保留即可；**待驗證**以舊版映像實測）。
4. LDAP volume 保留，不刪。

「LDAP → 資料庫」的後台轉換不在 #119 範圍（**待決 Q10**）。

## 11. 安全考量

| 風險 | 對策 |
|---|---|
| 空密碼匿名 bind | §4：驗證前拒絕；伺服器另停用匿名／unauthenticated bind（**待驗證**設定） |
| LDAP injection | DN 只由會員 Id 組成；不用使用者輸入組 filter |
| 明文密碼 | 只走 LDAPS、驗證伺服器憑證；不寫日誌、稽核、例外訊息；`slapd` 日誌等級不含密碼 |
| 服務帳號外洩 | 等同可接管所有 LDAP 帳號。機密以環境變數／secret 注入、不進 Git；只能從內部網路使用 |
| `super_admin` 不依賴 LDAP | LDAP 故障或遭入侵仍可管理平台 |
| 舊流程替 LDAP 帳號建立第二條登入路徑 | SetPassword、ForgotPassword、ResetPassword、社群自動綁定、社群發起綁定全部依 `auth_source` 拒絕；check constraint 兜底；以 BDD 逐一覆蓋 |
| 時間差探測 | LDAP bind 與 PBKDF2 耗時不同，可能分辨帳號類型。殘留風險 |
| 100 次停用 | LDAP 帳號無法用忘記密碼解除，改由 super_admin 重設解除 |
| 稽核 | 新增 `member.ldap_create`、`member.ldap_convert`、`member.ldap_password_reset`、`member.disable`、`member.enable`、`super_admin.migrate`、`ldap.drift`（指派 `super_admin` 視 Q6）；內容不含密碼 |

## 12. 受影響位置

### identity-api

| 檔案 | 變更 |
|---|---|
| `Entities/Member.cs`、`Infrastructure/Persistence/IdentityApiDbContext.cs`、`Migrations/` | §3、§10.1 |
| `Security/LoginGuard.cs` | verify 改非同步 |
| `Security/PasswordReentryGuard.cs` | 依 `auth_source` 分派；LDAP 不丟 `PasswordNotSetException` |
| `Security/PasswordChanger.cs` | LDAP 分支（不比對／寫資料庫歷史，§5.1 順序）。變更、到期、重設、首次設定的共同入口 |
| `Security/PasswordExpiryGuard.cs`、`Domain/PasswordPolicy.cs` | 到期判斷改看 `HasPassword`，否則 LDAP 帳號永不到期 |
| `Security/LoginGuardFilter.cs` | 503 `directory-unavailable` |
| `Security/AdministratorAccess.cs` | `admin`／`super_admin` 分兩個政策；2FA 要求 |
| `Security/SecurityAudit.cs` | 新動作 |
| `Handlers/LoginHandler.cs` | 驗證分派、`pwdReset` |
| `Handlers/ExpiredPasswordHandler.cs`、`Contracts`（ExpiredPasswordRequest）、`Validators/ExpiredPasswordRequestValidator.cs` | `currentPassword` |
| `Handlers/LoginTwoFactorHandler.cs` | 第二步後的到期／`pwdReset` 判斷 |
| `Handlers/ChangePasswordHandler.cs` | 傳入目前密碼給本人身分 exop |
| `Handlers/ForgotPasswordHandler.cs`、`ResetPasswordHandler.cs`、`SetPasswordHandler.cs` | LDAP 帳號拒絕（§5.6、§11） |
| `Handlers/SocialLoginHandler.cs`、`SocialIdentityHandler.cs`、`Controllers/SocialIdentitiesController.cs`、`ExternalAuthController.cs` | 禁止自動／手動綁定與社群登入 LDAP 帳號；`hasPassword` 回 true |
| `Handlers/EmailChangeHandler.cs` | 驗證分派（經 guard）；`mail` 屬性盡力同步 |
| `Handlers/TwoFactorHandler.cs` | `super_admin` 不可解除最後一種 |
| `Handlers/AdministratorHandler.cs`、`Controllers/AdministratorsController.cs`、`Contracts/AdministratorContracts.cs` | 僅 `super_admin`；清單需區分角色與 `auth_source`；撤銷只能對 `admin` |
| `Handlers/FirstAdminSetupHandler.cs`、`Program.cs`（啟動權杖判斷） | 改看有無 `super_admin`；建立／升級為 `super_admin` |
| `Controllers/MemberController.cs`（`password/status`） | 用 `HasPassword` 判斷 |
| `OAuth/Controllers/AuthorizationController.cs`、`ConsentController.cs`、`TokenController.cs` | §6.1。`role` claim 會出現 `super_admin` |
| `Health/MemberHealthChecks.cs`、`Program.cs`、`Dockerfile`、`IdentityApi.csproj` | DI、設定、`libldap2`、`System.DirectoryServices.Protocols` |
| 新增 | `Directory/`（介面與實作）、LDAP 帳號管理 Controller／Handler、定期比對 Worker |

`ChangePhoneHandler`、`LogoutAllDevicesHandler` 只透過 `PasswordReentryGuard`，不需改；`RegisterMemberHandler` 因 Email 唯一而不需改（補情境）。

### 其他

| 位置 | 變更 |
|---|---|
| `admin-api/AuthPolicies.cs` | 接受兩種角色；`super_admin` 要求 2FA（SQL） |
| `admin-web` | 角色顯示、只有 `super_admin` 看到管理員頁與 LDAP 操作、稽核動作篩選、2FA 引導；`nginx.conf`、Vite 代理新路徑 |
| `member-web` | 到期／首次改密碼表單加目前密碼；LDAP 帳號隱藏社群綁定；`two-factor-required` 導向；503 訊息 |
| `docker-compose*.yml`、`tools/openldap/` | §2.1（e2e 另需獨立 volume） |
| `docs/specs/identity-api-v1.yaml` | API First：新端點、新錯誤、角色值 |
| `docs/specs/admin-management.md`、`first-admin-setup.md`、`password-policy.md`、`login-backoff.md`、`social-login-spec.md` | 補 LDAP 與 `super_admin` 差異 |
| `CONTEXT.md`、`docs/state-machines.md` 與產圖腳本、`docs/specs/api-scenarios.md` | 新詞（Super Administrator、Authentication Source、Directory Account）、角色狀態 |
| `tests/`、`e2e/support/db-helper.ts` | Testcontainers 加 OpenLDAP（同一自建映像）；測試主機需有 `libldap`；`promoteToAdmin` 與管理員情境改角色 |

## 13. 待決事項

| # | 問題 | 選項（★建議） |
|---|---|---|
| Q1 | **矛盾**：寬限 0 ＋ `pwdMaxAge=180 天`時，到期帳號 bind 直接失敗[S2]，本人**無法**以本人身分改密碼，也分不出「到期」與「密碼錯」 | ★A. LDAP 不設 `pwdMaxAge`／`pwdExpireWarning`，180 天與 14 天提醒由應用程式依 `pwdChangedTime` 判斷（行為與資料庫帳號一致；代價：LDAP 本身不擋到期）<br>B. 設 `pwdMaxAge`，到期改密碼改用服務帳號重設（違反「本人改密碼用本人身分」）<br>C. 寬限改 1（違反已定案） |
| Q2 | `super_admin` 是否包含 `admin` 的審核與稽核查詢？定案只列各自職責 | ★A. 包含　B. 不包含（職責分離） |
| Q3 | 「員工」沒有對應角色。非管理員的員工能否用 LDAP？撤銷 LDAP 帳號的 `admin` 後怎麼辦？ | ★A. 允許 `role=member` ＋ `auth_source=ldap` 代表員工<br>B. LDAP 只給 `admin`，撤銷時必須同時停用<br>C. 新增 `employee` 角色 |
| Q4 | 誰能停用／啟用員工（目前無此功能） | ★A. 只有 `super_admin`　B. `admin` 可停用非管理員 |
| Q5 | 臨時密碼怎麼交付 | ★A. 畫面顯示一次給操作的 `super_admin`<br>B. 寄到對象 Email |
| Q6 | 升版與初始設定之後，誰能新增／降級 `super_admin`？定案有「須先降為 admin」但沒說誰降 | ★A. `super_admin` 可指派與撤銷（不可撤銷自己）<br>B. 只能改資料庫 |
| Q7 | LDAP 故障回 503 會讓外部分辨員工帳號 | ★A. 接受（照定案）<br>B. 密碼登入一律回一般錯誤（違反定案） |
| Q8 | 轉 LDAP 時清除資料庫密碼歷史，之後可沿用轉換前舊密碼 | ★A. 接受　B. 保留歷史雜湊，改密碼時應用程式另外比對 |
| Q9 | 「特殊符號」在應用程式與 ppm 定義不同 | ★A. 兩邊收斂為 ASCII 標點清單（LDAP 帳號）<br>B. 兩邊維持，接受少數密碼被 LDAP 拒絕 |
| Q10 | 是否需要「LDAP → 資料庫」轉換 | ★A. 本期不做　B. 納入拆單 4 |

## 14. 後續拆單

| 順序 | 內容 | 前置 |
|---|---|---|
| 1 | OpenLDAP 映像、compose、TLS、ppolicy／ppm、ACL；.NET on Linux PoC（下列） | Q1、Q9 |
| 2 | `super_admin` 角色、遷移、強制 2FA（不依賴 LDAP，可與 1 並行） | Q2、Q6 |
| 3 | `auth_source`、LDAP 登入、改密碼、到期、故障行為、SetPassword／忘記密碼／社群的阻擋 | 1、Q1、Q3、Q7 |
| 4 | 後台建立、轉換、重設、停用；定期比對 | 2、3、Q4、Q5、Q8、Q10 |

每單依專案規範：OpenAPI → BDD → 審核 → 實作。

**拆單 1 必驗清單**

1. §7.1 ACL：服務帳號讀不到密碼屬性；重設時品質／歷史仍生效。
2. `pwdReset` 帳號可 bind、可做 exop、其他操作被拒、改完後清除。
3. 寬限 0 與到期行為（佐證 Q1）。
4. `ppm` 四類字元、中文與空白、128 個多位元組字元。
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
