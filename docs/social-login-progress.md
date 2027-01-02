# 社群登入進度交接

> 更新：2027-01-02。給下一位 AGENT：先讀這份，再讀 `docs/specs/social-login-spec.md`、`docs/specs/line-social-login-spec.md`、`docs/specs/apple-social-login-spec.md`、`docs/specs/facebook-social-login-spec.md` 與 `docs/adr/0014-social-login-identity-and-linking.md`。

## 提供者完成度：5 家中完成 5 家

| 提供者 | 狀態 | 備註 |
|---|---|---|
| Google | ✅ 已完成 | 通用 OIDC 設定；信任 `email_verified` |
| Microsoft | ✅ 已完成 | OpenIddict 內建整合（tenant `common`）；email 一律視為未驗證，永不自動綁定 |
| LINE | ✅ 已完成 | 通用 OIDC（`id_token_key_type=JWK` 走 `ES256` 驗簽）；email 一律視為未驗證，永不自動綁定。`Social__Line__RequestEmail` 預設 `true`；若 Channel 尚未核准 Email address permission，設為 `false` 改只請求 `openid`、`profile` 並銜接補填 Email 流程 |
| Apple | ✅ 已完成 | 通用 OIDC + 即時 5 分鐘 ES256 `client_secret` JWT；`form_post` + `303` 同站 `GET` 單次核銷保留 `SameSite=Lax`；Private Relay 永不自動綁定；只在首次授權 `user` JSON 擷取姓名 |
| Facebook | ✅ 已完成 | 純 OAuth 2.0（OpenIddict Client 靜態設定＋Graph API `/me` ＋`appsecret_proof`）；email 一律視為未驗證，永不自動綁定；支援 `RequestEmail` 降級開關 |

## 第一階段工單 #97–#106 的內容

工單狀態以 GitHub Issues 為準。

| # | 內容 |
|---|---|
| 97 | Google 首次登入自動建立無密碼會員、外部身分資料表、假 OIDC 提供者 BDD |
| 98 | 回訪登入與登入安全 |
| 99 | 社群登入套用二階段驗證 |
| 100 | 同 email 自動綁定規則與 Microsoft |
| 101 | 拿不到 email 的補填流程、未驗證 email 新會員 |
| 102 | 無密碼會員以 Email 驗證碼設定密碼；敏感操作回 `password-not-set` |
| 103 | 綁定管理：列表、綁定、解除（需密碼）、軟刪除 |
| 104 | member-web 登入頁社群按鈕與回呼狀態 |
| 105 | member-web 綁定管理與設定密碼 |
| 106 | ADR 0014、導讀／狀態機文件、E2E 旅程三（社群登入進授權流程） |

## 加新提供者的做法

1. 先在 `docs/specs/social-login-spec.md` 與 `docs/specs/identity-api-v1.yaml`（`SocialProvider` enum）加入，API First。
2. `apps/identity-api/Social/SocialProviders.cs`：在 `DefaultIssuers` 加一組，並決定是否列入 `EmailVerifiedTrusted`（目前只有 google）；非通用 OIDC 的提供者另需調整 `RegistrationName` 與 OpenIddict 註冊。設定節 `Social:<Name>`（`Enabled`、`ClientId`、`ClientSecret`）。
3. BDD 照 `tests/IdentityApi.Tests/Features/Social/` 的寫法，用假 OIDC 提供者（`Support/FakeOidcProvider.cs`）；不連真的提供者。
4. 前端 `apps/member-web/src/components/SocialLoginButtons.vue` 加品牌按鈕與標誌（遵守各家品牌規範）；`types/auth.ts` 的 `SocialProviderName` 加值；`components/SocialIdentityList.vue` 的 `NAMES` 加名稱（漏加會有型別錯誤）；`components/SocialLoginNotice.vue` 的 `PROVIDER_NAMES` 與 `composables/useLoginHistory.ts` 的名稱對照也要加（漏加不會報錯，畫面會顯示「社群」或原始代碼）。
5. 跑全方案測試、突變測試、`npm run docs:build`。

## 已定的設計決策（不要重新討論）

- 身分以（提供者, `sub`）為準；Email 只用於自動綁定與建立新會員。
- 自動綁定須「提供者 email 已驗證」且「本站會員 email 已驗證」；比對不分大小寫；多筆符合一律要求先登入再綁定。
- 新會員自動建立為無密碼會員；拿不到 email 走補填流程（票證 15 分鐘＋瀏覽器 Cookie＋驗證碼）。
- 社群登入仍須通過會員自己的 2FA。
- 無密碼會員的敏感操作回 400 `password-not-set`，須先以 Email 驗證碼設定密碼。
- 解除綁定要目前密碼並採軟刪除（`unlinked_at`）；已解除的社群帳號只會得到 `link-required`。

## 已知限制與待決事項

1. **已決定並完成**：密碼登入停用中仍可發起綁定（#112）；停權由既有檢查擋下（`Pending` 亦同）。
2. #104、#105 完成時只驗證 `vue-tsc -b` 與 `vite build`；後續已於 `e2e/`（Playwright，mock API）涵蓋補填 Email 頁、綁定管理頁、登入頁各提供者品牌按鈕（LINE、Apple、Facebook）與登入紀錄顯示。實際外部提供者真實帳號的端到端 OAuth 登入尚未於瀏覽器實測。
3. **已決定並完成**：社群登入走到 2FA 時回呼已帶入 `methods` 與 `defaultMethod`（#238），前端依會員實際啟用的第二因子動態顯示，不再固定顯示全部三種選項。
4. 綁定時在提供者端取消，導回 `returnUrl?social=error&code=failed`（測試通過，但未針對 OpenIddict 取消時的 state 內容另行驗證）。

## 測試位置

- 後端：`tests/IdentityApi.Tests/Features/Social/`
- 跨服務：`tests/E2E.Tests/Features/SocialLoginIntegration.feature`
- 瀏覽器：`e2e/specs/member-web-social-signup.spec.ts`（補填 Email）、`e2e/specs/member-web-social-line.spec.ts`（LINE 按鈕品牌樣式、回呼提示、綁定清單、登入紀錄）、`e2e/specs/member-web-apple-social.spec.ts`（Apple 登入按鈕品牌樣式與名稱顯示）、`e2e/specs/member-web-facebook-social.spec.ts`（Facebook 按鈕與前端顯示）、`e2e/specs/api-connection-error.spec.ts`（綁定管理頁斷線）

## Apple 維運設定提醒

- 環境變數：`Social__Apple__Enabled`、`Social__Apple__ClientId`（Services ID）、`Social__Apple__TeamId`、`Social__Apple__KeyId`、`Social__Apple__PrivateKeyFile`（建議掛載 `.p8` ECDSA P-256 PKCS#8 PEM 檔案；若設定但讀檔或解析失敗採 Fail-Closed，不會回退至 `Social__Apple__PrivateKey`）。
- Apple Email Communication：正式環境須於 Apple Developer Console 註冊本站寄信網域與 SPF/DKIM，確保寄往 `@privaterelay.appleid.com` 的驗證碼與通知信可正常送達。
- 純 HTTP 本機／E2E 環境提醒：OpenIddict Client 的 Correlation Cookie 預設為 `SameSite=None`，若在純 HTTP（非 HTTPS）環境進行跨站 `form_post` 瀏覽器測試，現代瀏覽器會拒收未帶 `Secure` 的 `SameSite=None` Cookie，因此跨站 `form_post` 真實瀏覽器測試須於 HTTPS 或同站測試環境進行。

## Facebook 維運設定說明

- **環境變數**（設定節 `Social:Facebook`）：
  - `Social__Facebook__Enabled`：`true`／`false`
  - `Social__Facebook__ClientId`、`Social__Facebook__ClientSecret`：Meta App 憑證（缺值或空白時 Fail-Closed 視同未啟用）
  - `Social__Facebook__RequestEmail`：預設 `true`；若尚未取得或暫不請求 `email` 權限，可設 `false` 降級僅請求 `public_profile` 並由補填 Email 流程承接
  - `Social__Facebook__GraphApiVersion`：預設 `v22.0`（須符合 `^v\d+\.\d+$`）
  - `Social__Facebook__Issuer`：選用（正式環境留空，測試環境覆寫基底位址）
- **Meta App Live Mode 合規**：上線前須於 Meta App 後台填寫靜態「資料刪除指示網址（Data Deletion Instructions URL）」（說明會員可至會員中心解除 Facebook 綁定或聯絡客服），本階段不實作資料刪除回呼端點；建議開啟「Require App Secret」（後端已強制每次 `/me` 呼叫附帶 HMAC-SHA256 `appsecret_proof`）。

各單的突變測試結果見該單留言。
