# 社群登入（SSO）進度交接

> 更新：2026-12-16。給下一位 AGENT：先讀這份，再讀 `docs/specs/social-login-spec.md` 與 `docs/adr/0014-social-login-identity-and-linking.md`。

## 提供者完成度：5 家中完成 2 家

| 提供者 | 狀態 | 備註 |
|---|---|---|
| Google | ✅ 已完成 | 通用 OIDC 設定；信任 `email_verified` |
| Microsoft | ✅ 已完成 | OpenIddict 內建整合（tenant `common`）；email 一律視為未驗證，永不自動綁定 |
| LINE | ⬜ 未做 | 需先確認平台申請與審核；email 需另外申請權限，可能拿不到 → 走補填流程 |
| Apple | ⬜ 未做 | 需 Apple Developer 帳號；client secret 為 JWT；只在首次授權回傳姓名；可能是 private relay email |
| Facebook | ⬜ 未做 | 應用審核最麻煩；email 不穩定、無 `email_verified`，建議一律視為未驗證 |

## 工單 #97–#106 全部完成（皆已推送、留言、未關閉）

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

## 加新提供者的做法（LINE、Apple、Facebook）

1. 先在 `docs/specs/social-login-spec.md` 與 `docs/specs/identity-api-v1.yaml`（`SocialProvider` enum）加入，API First。
2. `apps/identity-api/Social/SocialProviders.cs` 加一組：決定 `TrustsEmailVerified`（目前只有 google 為 true）與 `RegistrationName`；設定節 `Social:<Name>`（`Enabled`、`ClientId`、`ClientSecret`）。
3. BDD 照 `tests/IdentityApi.Tests/Features/Social/` 的寫法，用假 OIDC 提供者（`Support/FakeOidcProvider.cs`）；不連真的提供者。
4. 前端 `apps/member-web/src/components/SocialLoginButtons.vue` 加品牌按鈕與標誌（遵守各家品牌規範）；`types/auth.ts` 的 `SocialProviderName` 加值。
5. 跑全方案測試、突變測試、`npm run docs:build`。

## 已定的設計決策（不要重新討論）

- 身分以（提供者, `sub`）為準；Email 只用於自動綁定與建立新會員。
- 自動綁定須「提供者 email 已驗證」且「本站會員 email 已驗證」；比對不分大小寫；多筆符合一律要求先登入再綁定。
- 新會員自動建立為無密碼會員；拿不到 email 走補填流程（票證 15 分鐘＋瀏覽器 Cookie＋驗證碼）。
- 社群登入仍須通過會員自己的 2FA。
- 無密碼會員的敏感操作回 400 `password-not-set`，須先以 Email 驗證碼設定密碼。
- 解除綁定要目前密碼並採軟刪除（`unlinked_at`）；已解除的社群帳號只會得到 `link-required`。

## 已知限制與待決事項

1. **已決定並完成**：暫時鎖定（Lockout）期間發起綁定回 423（`GET /member/social-identities/{provider}/link`），與社群登入一致；Suspended 與 Pending 仍由既有檢查擋下。
2. 前端沒有測試框架，#104、#105 只驗證 `vue-tsc -b` 與 `vite build`，未在瀏覽器實測。
3. 社群登入走到 2FA 時回呼只帶票證、不帶可用方式；前端暫時提供 totp／email-otp／復原碼三種。
4. 專案內有已追蹤的舊編譯檔（如 `apps/member-web/src/types/auth.js`），vite 會優先解析它們，所以不要在 `types/auth.ts` 加執行期匯出。
5. 綁定時在提供者端取消，導回 `returnUrl?social=error&code=failed`（測試通過，但未針對 OpenIddict 取消時的 state 內容另行驗證）。

## 測試現況（2026-12-16）

Admin 42／Developer 86／E2E 18／Identity 802，全過；`tests/IdentityApi.Tests/Features/Social/` 約 159 個情境。突變測試各單皆有跑，存活者皆判定為等價。
