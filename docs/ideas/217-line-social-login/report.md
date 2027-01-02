# #217 LINE 社群登入完成報告（路線 B）

- **想法工單**：#217
- **規格工單**：#220（[docs/specs/line-social-login-spec.md](../../specs/line-social-login-spec.md)）
- **實作工單**：#221（後端整合與 BDD）、#222（前端按鈕、文案同步與 E2E）
- **完成日期**：2027-01-02

## 交付摘要

1. **後端整合（#221，已併回 `main` `8edd3b9`）**：
   - `apps/identity-api/Social/SocialProviders.cs` 實作 `Social:Line` 設定驗證（Fail-Closed）、`id_token_key_type=JWK`（`ES256`）與 `RequestEmail` 降級開關，維持 `TrustsEmailVerified = false`。
   - `docs/specs/identity-api-v1.yaml` 補入 `line` enum 並重建 OpenAPI 合併檔與指南 HTML。
   - 新增 `SocialLoginLine.feature` 與 `SocialLoginSteps.Line.cs` BDD 測試並於 `FakeOidcProvider` 支援 LINE JWK 驗簽與可切換無 Email 授權模擬。
2. **前端與 E2E（#222，已併回 `main` `0c1665f`）**：
   - `apps/member-web` 補齊 LINE 品牌登入按鈕（`#06C755` 底色、白色官方對話泡泡 SVG、分隔線、Hover/Press 遮罩、「使用 LINE 登入」）、`types/auth.ts`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`useLoginHistory.ts`。
   - 新增 `e2e/specs/member-web-social-line.spec.ts` 4 條瀏覽器檢核。
   - 更新 `docs/social-login-progress.md` 標示 LINE 完成與 `Social__Line__RequestEmail` 維運說明。

## 驗證結果

- `#221` 併回前完整測試：`IdentityApi.Tests` 1862/0、`DeveloperApi.Tests` 182/0、`AdminApi.Tests` 131/0、`DemoHub.Tests` 8/0、`E2E.Tests` 19/0、`npm run test:e2e` 222/0、`check-scenarios.sh` 通過。
- `#222` 併回前完整測試（含 `#221`/`#225`/`#227`）：.NET 5 個專案共 2,306 筆全數通過、隔離 Playwright `npm run test:e2e` 226 passed、`check-scenarios.sh` 與 `npm run check` 通過。
- 本機 `main` 尚未推送至遠端。
