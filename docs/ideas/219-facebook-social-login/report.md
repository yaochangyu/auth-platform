# #219 Facebook 社群登入完成報告（路線 B）

- **想法工單**：#219
- **規格工單**：#226（[docs/specs/facebook-social-login-spec.md](../../specs/facebook-social-login-spec.md)）
- **實作工單**：#227（後端純 OAuth 2.0 整合與 BDD）、#228（前端按鈕、文案同步與 E2E）
- **完成日期**：2027-01-02

## 交付摘要

1. **後端整合（#227，已併回 `main` `d0bfc3f`）**：
   - `apps/identity-api/Social/SocialProviders.cs` 實作 `Social:Facebook` Fail-Closed 設定驗證與純 OAuth 2.0 靜態端點組裝（`www.facebook.com`/`graph.facebook.com` + `GraphApiVersion` 預設 `v22.0`、`client_secret_post`、`RequestEmail` 降級開關、`TrustsEmailVerified = false`）。
   - 於 `PrepareUserInfoRequestContext` 依 `ClientSecret` 計算 UTF-8 HMAC-SHA256 小寫 `appsecret_proof` 附加於 `/me` 查詢參數，於 `HandleUserInfoResponseContext` 將非空白 `id` 映射為 `Claims.Subject`。
   - 新增 `FakeFacebookProvider.cs`、`SocialLoginFacebook.feature` 與 `SocialLoginFacebookSteps.cs` BDD 測試。
2. **前端與 E2E（#228，已併回 `main` `ed47794`）**：
   - `apps/member-web` 補齊 Facebook Meta 品牌按鈕（`#1877F2` 底色、Hover `#166FE5`、純白「使用 Facebook 登入」與官方白色「f」SVG）、`types/auth.ts`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`useLoginHistory.ts`。
   - 新增 `e2e/specs/member-web-facebook-social.spec.ts` 5 條瀏覽器檢核。
   - 更新 `docs/social-login-progress.md` 與 `Social__Facebook__*`、Meta App Live Mode 靜態資料刪除指示網址維運說明。

## 驗證結果

- `#227` 併回前完整測試（含 `#221`）：.NET 5 個專案共 2,237 筆全數通過、`npm run test:e2e` 222 passed、`check-scenarios.sh` 通過。
- `#228` 併回前完整測試（含 `#221`/`#225`/`#227`/`#222`）：.NET 5 個專案共 2,306 筆全數通過、`npm run test:e2e` 231 passed、`check-scenarios.sh` 與 `npm run check` 通過。
- 本機 `main` 尚未推送至遠端。
