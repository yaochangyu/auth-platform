# #218 Apple 社群登入完成報告（路線 B）

- **想法工單**：#218
- **規格工單**：#223（[docs/specs/apple-social-login-spec.md](../../specs/apple-social-login-spec.md)）
- **實作工單**：#225（後端整合、form_post 回呼與 BDD）、#224（前端按鈕、文案同步與 E2E）
- **完成日期**：2027-01-02

## 交付摘要

1. **後端整合（#225，已併回 `main` `6b33372`）**：
   - `apps/identity-api/Social/SocialProviders.cs` 實作 `Social:Apple` Fail-Closed 設定檢核、`Social__Apple__PrivateKeyFile`（ECDSA P-256 PKCS#8 `.p8`）與即時 5 分鐘 `ES256` `client_secret` JWT 產生器。
   - 新增 `SocialCallbackTicket` 資料表 Migration（`20270102045506_AddSocialCallbackTickets`）、`SocialCallbackHandler`、`POST /api/v1/auth/external/apple/callback`（`form_post` → `303 See Other` → 同站 `GET /callback/complete` 單次原子核銷，保留 `SameSite=Lax` Session 與安全標頭），封鎖 Apple 走 `GET /callback`，並強制 Private Relay／`is_private_email` 永不自動綁定與首次授權 `user` JSON 姓名擷取。
   - 新增 `SocialLoginApple.feature`、`SocialLoginAppleConfig.feature`、`SocialLoginAppleEmailAndSecurity.feature` 與 `SocialLoginAppleSteps.cs` BDD 測試。
2. **前端與 E2E（#224，已併回 `main` `f62d7dd`）**：
   - `apps/member-web` 補齊 Apple 黑底白字 HIG 品牌按鈕（「使用 Apple 登入」與純白 Apple SVG）、`types/auth.ts`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`useLoginHistory.ts`。
   - 新增 `e2e/specs/member-web-apple-social.spec.ts` 5 條瀏覽器檢核。
   - 更新 `docs/social-login-progress.md`（5 家提供者全數完成）與 `Social__Apple__*`、SPF/DKIM、純 HTTP Correlation Cookie 維運提醒。

## 驗證結果

- `#225` 併回前完整測試（含 `#221`/`#227`）：.NET 5 個專案共 2,306 筆全數通過、`npm run test:e2e` 222 passed、`check-scenarios.sh` 與 `npm run check` 通過。
- `#224` 併回前完整測試（含全部 5 家提供者）：.NET 5 個專案共 2,306 筆全數通過（`IdentityApi.Tests` 1966、`DeveloperApi.Tests` 182、`AdminApi.Tests` 131、`DemoHub.Tests` 8、`E2E.Tests` 19）、隔離 Playwright `npm run test:e2e` 236 passed、`check-scenarios.sh` 與 `npm run check` 通過。
- 本機 `main` 尚未推送至遠端。
