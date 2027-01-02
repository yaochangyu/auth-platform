# 提案審查報告：#217 LINE 社群登入整合

- **審查標的**：`docs/ideas/217-line-social-login/idea.md`、`docs/ideas/217-line-social-login/proposal.md`
- **審查結論**：**通過**

---

## 一、結論

**通過**。

`proposal.md` 完整回應了 `idea.md` 的目標、不做什麼（Out of Scope）與所有 6 項假設／待決項目，設計決策前後一致、安全邊界明確，且成功修正了原想法單中未核准 Email 權限時可能觸發 `invalid_scope` 的實務風險。範圍控制得當，未見越界或需求膨脹，無阻塞項目，可進入下一階段實作規劃。

---

## 二、審查要點（逐項對照 `idea.md` 與 `proposal.md`）

| 審查項目 | `idea.md` 要求／假設 | `proposal.md` 回應與審查結果 | 判定 |
| --- | --- | --- | --- |
| **目標與核心功能** | 補齊第三家提供者 LINE（`line`）；支援訪客登入／建立無密碼會員／無 Email 補填流程、既有會員綁定／解綁、維持既有 2FA／信任裝置／登入紀錄／停權／員工規則；支援環境變數開關與文件／前端／測試補齊。 | §1、§2.2–§2.5、§3 完整覆蓋上述全部項目，無遺漏。 | 符合 |
| **範圍邊界（Out of Scope）** | 不更動 ADR 0014 核心規則、不做 Apple/Facebook、不串 Messaging API／`bot_prompt`／頭像儲存、不做後台專屬登入、測試不連真實 LINE 伺服器、不變更員工禁用規則。 | §1 完整承接所有排除項目；僅針對 `idea.md` §4.3 待決項目新增 `Social__Line__RequestEmail` 開關，屬合理收斂，未見範圍膨脹。 | 符合 |
| **1. `id_token` 簽章演算法與 OpenIddict 註冊方式** | 採用通用 OIDC `OpenIddictClientRegistration`（`Issuer = https://access.line.me`），於 `PrepareTokenRequestContext` 僅針對 LINE 補上 `id_token_key_type=JWK`，走 `ES256`＋JWKS 驗簽。 | §2.1 明確採用通用 OIDC 註冊與 `PrepareTokenRequestContext` 注入 `id_token_key_type=JWK`，並特別指明「依提供者名稱（`line`）判斷而非比對正式 Issuer URL」，確保測試環境覆寫 `Social__Line__Issuer` 時行為一致。 | 符合 |
| **2. Email 信任策略** | 比照 Microsoft 不列入 `EmailVerifiedTrusted`（`TrustsEmailVerified = false`），永不自動綁定同 Email 既有會員，新會員有 Email 標記未驗證、無 Email 走補填流程。 | §2.2 完整定案，涵蓋既有 `(line, sub)`、同 Email 既有會員（含 `Active`、`Pending`、`Suspended`、LDAP 員工，不分大小寫）永不自動綁定、新會員標記未驗證，以及無 Email／格式不合法／超過 254 字元走既有 15 分鐘單次票證＋HttpOnly Cookie＋驗證碼補填流程。 | 符合 |
| **3. 授權 Scope 策略** | 假設維持 `openid`、`email`、`profile`，並待確認是否需設定開關控制 `email` scope。 | §2.3 指出未核准 Email 權限之 LINE Channel 帶 `email` scope 會觸發 `invalid_scope`，故新增 `Social__Line__RequestEmail`（預設 `true`；設為 `false` 時只請求 `openid`、`profile` 並平滑降級走補填流程），具體解決原假設盲點。 | 符合 |
| **4. LINE 品牌按鈕規範與文案** | `#06C755` 綠底、白字與官方對話泡泡 SVG、8% 黑分隔線、Hover 10%／Active 30% 黑遮罩；文字「使用 LINE 登入」；同步更新 `member-web` 相關元件。 | §2.4 完整落實官方規範與文案，並補充 loading／disabled 狀態的視覺對比度要求，同時列出 `auth.ts`、`SocialIdentityList.vue`、`SocialLoginNotice.vue`、`useLoginHistory.ts` 4 處同步清單。 | 符合 |
| **5. 假提供者（`FakeOidcProvider`）測試方式** | 擴充支援 `ES256`＋EC P-256 JWKS、可選檢核 `id_token_key_type=JWK`、可省略 `email_verified`，不破既有 Google／Microsoft 測試。 | §3.1–§3.3 完整對應，列出 6 項必測 BDD 情境（涵蓋預設端點、ES256＋JWK 驗簽、同 Email 不自動綁定、無／不合法 Email 補填、`RequestEmail=false` 降級、綁定／解綁與停權／員工回歸）及前端建置與完整回歸指令。 | 符合 |
| **6. 文件與 ADR** | 更新 `docs/adr/0014-social-login-identity-and-linking.md` 或另立 ADR，並評估 `GLOSSARY.md` 是否新增詞彙；更新 OpenAPI／規格／進度文件。 | §2.5 與 §4 明確定案：補充 ADR 0014 不另立新 ADR、`GLOSSARY.md` 僅補範例不增詞彙，並規範 `identity-api-v1.yaml`、`social-login-spec.md`、`social-login-progress.md` 更新及以 `npm run docs:build` 重新產出衍生檔。 | 符合 |

---

## 三、問題或風險（非阻塞建議）

本次審查未發現阻塞性缺陷、設計矛盾或明顯安全漏洞（帳號接管防護與非對稱驗簽設計皆已閉環）。以下提供 3 點**非阻塞建議**供實作階段留意：

1. **避免事件注入誤影響其他提供者**：實作 `PrepareTokenRequestContext` 依提供者名稱（`line`）注入 `id_token_key_type=JWK` 時，建議在測試中同時確認 Google／Microsoft 的 token 請求不會被帶入該參數，避免未來相容性問題。
2. **`Social__Line__RequestEmail` 預設值與降級測試細節**：實作設定繫結時，確保環境變數未設定時預設為 `true`；在情境 5（`RequestEmail=false`）的 BDD 測試中，建議同時驗證授權端點請求的 `scope` 不含 `email` 且 `FakeOidcProvider` 依實際請求或設定不回傳 `email` claim，完整覆蓋降級路徑。
3. **前端 E2E 覆蓋界定**：§3.3 已納入隔離的 `npm run test:e2e` 回歸驗證，建議於實作計畫階段明確確認是否補充至少一條 LINE 前端畫面／按鈕樣式或登入紀錄顯示的 E2E 檢核，以確保品牌按鈕與前端文案對應無誤。
