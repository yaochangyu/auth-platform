# 0014. 社群登入：外部身分、綁定規則與無密碼會員

- **狀態 (Status)**: 已採納 (accepted)
- **日期 (Date)**: 2026-12-16
- **規格**: `docs/specs/social-login-spec.md`；API 契約見 `docs/specs/identity-api-v1.yaml` 的 Social Login 分組

## 背景脈絡 (Context)

會員中心登入頁要串接第三方社群登入（第一階段 Google、Microsoft；之後 LINE、Apple、Facebook）。社群登入會帶來四個容易出事的問題：怎麼認定「同一個人」、同 Email 的既有會員能不能自動綁定、沒有密碼的會員做敏感操作怎麼辦、解除綁定後該社群帳號還能不能回來。

## 決策 (Decision)

1. **身分以（提供者, `sub`）為準，不以 Email 為準**：資料表 `external_identities` 對（Provider, Subject）唯一；不儲存提供者的 Token。Email 只用來決定「要不要自動綁定」與建立新會員。
2. **實作用 OpenIddict Client**（服務本來就用 OpenIddict），Google 與 LINE 以通用 OIDC 設定、Microsoft 以內建整合；state、nonce、PKCE 由元件處理。LINE Token 端點預設以 `HS256` 簽發 `id_token`，但 Discovery 僅公開 `ES256` JWKS，因此於 OpenIddict Client 的 `PrepareTokenRequestContext` 事件中依提供者名稱（`line`）注入 `id_token_key_type=JWK`，統一走標準非對稱 `ES256`＋JWKS 驗簽；另提供選用設定 `Social__Line__RequestEmail`（預設 `true`）供尚未核准 Email 權限之 Channel 降級為僅請求 `openid`、`profile`。BDD 以行程內的假 OIDC 提供者簽發真實簽章的 `id_token`（含 `ES256` 與 `id_token_key_type=JWK` 驗證），走完整 HTTP 流程。
3. **自動綁定只在兩邊 Email 都已驗證時發生**：提供者回報 `email_verified` 且本站會員 Email 也已驗證才綁定。**Microsoft 與 LINE 的 email 一律視為未驗證**（Microsoft 無法確認已驗證，避免帳號預先佔用攻擊；LINE `id_token` 不含 `email_verified` claim，不推定已驗證），永不自動綁定；Email 比對不分大小寫，多筆符合或同提供者已綁定其他 `sub` 時一律要求先登入再綁定；被鎖定、停權的同 Email 會員在綁定前就拒絕。（註：鎖定部分已由 [ADR-0015](./0015-login-backoff-replaces-lockout.md) 取代；退避或停用密碼的會員仍可自動綁定並登入，只有停權與未啟用會被拒。）
4. **新使用者自動建立無密碼會員**（`password_hash` 可為空）；提供者的 Email 未驗證時建立會員但標記 Email 未驗證；拿不到可用 Email 時走補填流程（15 分鐘單次票證＋綁定發起瀏覽器的 HttpOnly Cookie＋Email 驗證碼）。
5. **社群登入仍須通過會員自己開啟的二階段驗證**，信任裝置規則不變；社群登入不能成為繞過 2FA 的後門。
6. **無密碼會員的敏感操作一律回 400 `password-not-set`**（不計失敗、不鎖定），引導先以 Email 驗證碼設定密碼；設定密碼後的其他規則完全不變，並使其他 Session 與 Token 失效。
7. **解除綁定需要目前密碼，並採軟刪除**：因為一定要有密碼，解除後必定還能用密碼登入，所以沒有「唯一登入方式」的 409。軟刪除（`unlinked_at`）保留（提供者, `sub`）的紀錄：同一個社群帳號之後登入只會得到 `link-required`，不會自動綁回、也不會建立新會員（否則解除形同無效）；已登入的會員可在綁定流程重新啟用或轉移該身分。（會員, 提供者）對未解除的列唯一。
8. **綁定流程**：已登入會員導向提供者，回呼時目前登入的會員必須與發起的會員相同才綁定；已被使用或同提供者重複導回 `already-linked`。

## 後果 (Consequences)

- 正面：社群身分無法靠 Email 搶佔既有帳號；沒有密碼的會員不會被鎖在敏感操作之外；解除綁定真的讓該社群帳號失去進入權。
- 代價：Microsoft 與 LINE 登入同 Email 的既有會員必須先以原方式登入再手動綁定；無密碼會員要多一步設定密碼才能解除綁定、改 Email 等。
- 之後加入 Apple、Facebook 時，只需在提供者清單與設定增加一組，並為各家的 Email 可信度決定是否信任 `email_verified`。
