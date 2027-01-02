# 審查報告：想法單 #218（Apple 社群登入整合）提案書

- **審查結論**：**通過**

---

## 審查摘要

### 已知事實（Known Facts）
1. `proposal.md` 已完整承接 `idea.md` 的所有功能目標、Out of Scope 邊界（含明確排除 Apple Server-to-Server Notification、原生 iOS Token 交換、Facebook 與後台專屬登入）以及 9 項待決項目（Q1–Q11 已全數收斂）。
2. 核心架構決策彼此一致且無自相矛盾：單一 OpenIddict 實作路徑、每次換票即時簽發 5 分鐘 ES256 `client_secret` JWT、`Social:Apple` 設定契約與 Fail-Closed 行為、維持全站 `SameSite=Lax` Cookie 並以 `POST /callback` → 寫入單次短效 `social_callback_tickets` → `303 See Other` → 同站 `GET /callback/complete` 原子核銷、`email_verified` 與 `is_private_email` 信任邊界、首次授權姓名擷取與不覆寫策略、Apple HIG 黑底白字按鈕與前端同步點、OpenAPI／規格書／ADR 0014／`GLOSSARY.md` 更新範圍。
3. 測試策略規劃透過擴充行程內 `FakeOidcProvider` 覆蓋 ES256 `client_secret` 驗簽與 claims 檢核、`response_mode=form_post`、首次授權 `user` JSON、取消授權、單次票證防重放、跨站 `POST` 轉同站 `GET` 的綁定與 2FA 信任裝置，以及 Private Relay 邊界，不依賴真實 Apple 伺服器。

### 推論
1. `proposal.md` 已具備作為 `/to-spec` 與後續實作唯一依據的完整度，不存在架構衝突、過度設計或阻斷性安全漏洞。
2. 提案書在少數實作細節上保留了二選一彈性（OpenIddict `AddApple` vs. 通用 `OpenIddictClientRegistration`、票證編碼採 Data Protection vs. 256-bit 高熵不透明碼），且有幾項邊界防禦（如 `user.email` 不可信、`PrivateKeyFile` 失敗不回退、`returnUrl` 驗證、HTTP 安全標頭與型別測試案例）尚未明文定死；這些皆屬於 `/to-spec` 階段收斂的工程細節，不影響本次提案書通過。

### 建議
建議**通過**本提案書並進入 `/to-spec`，同時將下方「不阻斷的提醒事項（Non-blocking Notes）」納入規格書明文定案，確保實作時無歧義與邊界缺漏。

---

## 逐項檢核結果

### 1. 覆蓋度與一致性：**通過**
| 檢核項目（對應 `idea.md`） | `proposal.md` 對應章節 | 結果與說明 |
|---|---|---|
| 目標與 Out of Scope | §1 | 完整對齊，未越界亦未遺漏既有 ADR 0014 規則與維運作業邊界。 |
| OpenIddict 整合與測試切換 | §2.1 | 明確要求單一實作路徑，禁止正式／測試雙軌分岐。 |
| ES256 `client_secret` JWT 與金鑰設定 | §2.1、§2.2 | 完整定義 Header/Payload、5 分鐘短效即時簽發、`Social:Apple` 全欄位、`PrivateKeyFile` 優先序與 Fail-Closed。 |
| `form_post` 與 `SameSite=Lax` Cookie | §2.3 | 明確不降級全站 Cookie，改採 `303 See Other`＋`social_callback_tickets` 轉同站 `GET` 原子核銷。 |
| 僅首次授權回傳姓名 | §2.5 | `scope=openid email name`、姓名解析 fallback 順序、50 字元截斷、回訪不覆寫、補填流程沿用 `SocialSignupTicket.Name`。 |
| Private Relay Email 與 `email_verified` | §2.4 | 明確選用「已驗證即標記新會員 Email 已驗證（含 Private Relay），但自動綁定嚴格限 `email_verified == true && is_private_email != true`」；字串／布林雙型別相容。 |
| Apple 品牌按鈕與前端更新 | §2.6 | 明確定義黑底白字（`#000000`／`#FFFFFF`）、文案「使用 Apple 登入」與 `member-web` 5 處對應檔案。 |
| 提供者端帳號刪除／撤銷通知（S2S） | §1、§4 | 明確決策本階段不做並說明理由，記入 ADR 0014。 |
| 測試與文件（OpenAPI／ADR／GLOSSARY） | §2.7、§3、§4 | 完整涵蓋 API First、規格書、`npm run docs:build`、ADR 0014 補充與 `GLOSSARY.md` 處理。 |

### 2. 安全性與邊界條件：**通過（附實作提醒）**
- **重放與多實例競爭**：`social_callback_tickets` 以 2 分鐘短效搭配資料庫條件式原子更新（`WHERE Id = @id AND Provider = @provider AND ConsumedAt IS NULL AND ExpiresAt > @now`），可有效防範多實例競爭與票證重放，亦透過 `Provider` 條件防止跨提供者混用票證。
- **綁定流程與 CSRF**：維持 `.AspNetCore.Cookies` 與 `TrustedDeviceCookie` 為 `SameSite=Lax`，且於同站 `GET /callback/complete` 核銷後比對目前登入會員與票證內 `LinkMemberId` 是否一致，可防止跨帳號綁定與 CSRF。
- **PII 外洩防範**：明確禁止將 `email`、`sub` 等 PII 放入 `303` 導向 URL，僅傳遞不透明票證 ID。
- **`.p8` 私鑰與 Fail-Closed**：缺欄位、檔案不可讀或私鑰格式無效時視同未啟用（不進清單、端點 404、啟動告警但不崩潰），並明文禁止日誌印出私鑰。
- **Private Relay 與 `email_verified`**：將 `is_private_email == true` 排除於自動綁定之外，碰撞時導向 `social=link-required&provider=apple`，可有效防範因隱藏信箱或未驗證信箱導致的帳號接管。

### 3. 可測試性與可實作性：**通過（附實作提醒）**
- **離線可測性**：`FakeOidcProvider` 擴充涵蓋 `form_post` 表單回呼（含 `user` JSON 與 `error=user_cancelled_authorize`）、`/token` 端點 ES256 `client_secret` 驗簽與 claims（`kid`、`iss`、`sub`、`aud`、`exp - iat`）檢核，以及 `email_verified`／`is_private_email` 值與型別控制，無須連向真實 Apple 伺服器即可驗證所有關鍵風險點。
- **BDD 情境完整度**：§3.2 的 7 大情境完整覆蓋 Fail-Closed、首次登入與姓名擷取、票證單次核銷與重放、取消授權、Private Relay 邊界、回訪不覆寫姓名、跨站 `form_post` 下的綁定流程與 2FA 信任裝置。
- **簡潔性**：無過度設計，妥善重用既有 `SocialSignupTicket`、背景過期清理機制、既有綁定／2FA／登入紀錄流程與 ADR 0014。

---

## 不阻斷的提醒事項（Non-blocking Notes，供 `/to-spec` 與實作收斂）

1. **在 `/to-spec` 階段先收斂兩項二選一設計**：
   - 確認 OpenIddict 7.5.0 `AddApple()` 是否支援覆寫 `Issuer` 指向 `FakeOidcProvider`；若改採通用 `OpenIddictClientRegistration`，規格中須明訂如何在 OpenIddict Client 事件中解析 `form_post` 的 `user` JSON，並確保 `user` 欄位缺失或為畸形 JSON 時採容錯略過（不中斷登入流程）。
   - `social_callback_tickets` 票證識別碼在規格中定案單一做法（建議直接採 256-bit 高熵不透明碼，並明確規範回應標頭帶 `Cache-Control: no-store`、`Referrer-Policy: no-referrer`，且禁止在應用程式日誌印出 `ticket` 原文）。
2. **嚴格禁止信任未簽章表單內的 `user.email`**：
   - 規格須明訂 Email 一律僅取自經 RS256 驗簽之 `id_token`，絕不從未簽章的 `form_post` 表單 `user` JSON 讀取 `email`。
3. **細化 Fail-Closed 與私鑰載入邊界**：
   - 建議於規格明訂：當 `PrivateKeyFile` 有設定值但讀檔失敗或內容無效時，應**直接 Fail-Closed，不可靜默 fallback 到 `PrivateKey`**。
   - 啟動載入時須實際解析並驗證為合法的 **ECDSA P-256（PKCS#8 PEM）** 私鑰（而非僅檢查非空），避免執行期換票時才發生 500 錯誤；若透過環境變數 `PrivateKey` 注入，建議相容字面 `\n` 換行字元。
4. **`POST /callback` 失敗時之開放重新導向防護**：
   - `POST /callback` 驗證失敗或使用者取消時直接 `303` 導回 `returnUrl?social=error&code=failed`，規格須明訂沿用既有同站／白名單 `returnUrl` 驗證（驗證失敗或無 `returnUrl` 一律退回預設會員登入頁），避免開放重新導向。
5. **`is_private_email` 異常值防禦與 BDD 型別覆蓋**：
   - 對 `is_private_email` 建議區分「欄位缺失（視為 `false`）」與「欄位存在但無法解析（保守視為 `true` 不自動綁定）」，並可輔以 `@privaterelay.appleid.com` 網域作為防禦深度。
   - BDD 測試建議補測 `email_verified`／`is_private_email` 為 JSON **布林值**（`true`/`false`）以及 `email_verified == false` 時不自動綁定且不標記已驗證的案例。
6. **純 HTTP 本機／E2E 環境之 Correlation Cookie 提醒**：
   - 既有 `idea.md` 提及 OpenIddict Correlation Cookie 預設 `SameSite=None`，若未來有人將 E2E 擴展至真實瀏覽器走完整 Apple 跨站 `POST` 流程，純 HTTP 環境將受限於瀏覽器 `SameSite=None; Secure` 規範，建議於規格或測試文件附註說明。
