# 0014. 社群登入：外部身分、綁定規則與無密碼會員

- **狀態 (Status)**: 已採納 (accepted)
- **日期 (Date)**: 2026-12-16
- **規格**: `docs/specs/social-login-spec.md`；API 契約見 `docs/specs/identity-api-v1.yaml` 的 Social Login 分組

## 背景脈絡 (Context)

會員中心登入頁要串接第三方社群登入（第一階段 Google、Microsoft；之後 LINE、Apple、Facebook）。社群登入會帶來四個容易出事的問題：怎麼認定「同一個人」、同 Email 的既有會員能不能自動綁定、沒有密碼的會員做敏感操作怎麼辦、解除綁定後該社群帳號還能不能回來。

## 決策 (Decision)

1. **身分以（提供者, `sub`）為準，不以 Email 為準**：資料表 `external_identities` 對（Provider, Subject）唯一；不儲存提供者的 Token。Email 只用來決定「要不要自動綁定」與建立新會員。
2. **實作用 OpenIddict Client**（服務本來就用 OpenIddict），Google 與 LINE 以通用 OIDC 設定、Microsoft 以內建整合；state、nonce、PKCE 由元件處理。LINE Token 端點預設以 `HS256` 簽發 `id_token`，但 Discovery 僅公開 `ES256` JWKS，因此於 OpenIddict Client 的 `PrepareTokenRequestContext` 事件中依提供者名稱（`line`）注入 `id_token_key_type=JWK`，統一走標準非對稱 `ES256`＋JWKS 驗簽；另提供選用設定 `Social__Line__RequestEmail`（預設 `true`）供尚未核准 Email 權限之 Channel 降級為僅請求 `openid`、`profile`。Apple 採單一實作路徑（正式與 BDD 測試覆寫 `Issuer` 時走同一條路徑），每次向 Token 端點換票時以 `TimeProvider` 即時簽發 5 分鐘短效 ES256 `client_secret` JWT（`.p8` 私鑰優先以 `Social__Apple__PrivateKeyFile` 掛載，亦支援 `Social__Apple__PrivateKey`）；因 Apple 請求 `email`/`name` 時強制使用跨站 `response_mode=form_post`，為維持全站 `.AspNetCore.Cookies` 與 `TrustedDeviceCookie` 的 `SameSite=Lax` 防護，`POST` 回呼驗完 OpenIddict 後寫入極短效（2 分鐘）單次核銷資料表 `social_callback_tickets`，以 `303 See Other` 導向同站 `GET .../callback/complete` 接續讀取 `SameSite=Lax` Cookie 完成綁定與信任裝置 2FA 判定（`POST` 取消或驗證失敗時亦以 `303` 導回）。Facebook 為純 OAuth 2.0（無 OIDC Discovery 與 `id_token`），且 OpenIddict 7.5.0 內建 `AddFacebook` 寫死已淘汰之 Graph API `v16.0` 且無法覆寫版本或測試端點，故採單一通用 OAuth 2.0 `OpenIddictClientRegistration` 靜態設定（預設 Graph API 版本 `v22.0`，可由 `Social__Facebook__GraphApiVersion` 調整並檢核 `^v\d+\.\d+$`；測試覆寫 `Social__Facebook__Issuer` 時組裝至同基底路徑並保留版本段），以機密用戶端 `client_secret_post` 與 OpenIddict `state`/correlation cookie 防護換票，隨後以 `Authorization: Bearer` Header 呼叫 Graph API `/me` 並於事件中附加 `fields`（依 `Social__Facebook__RequestEmail` 決定 `id,name,email` 或 `id,name`，預設 `true`；授權 scope 對應為 `public_profile,email` 或 `public_profile`）與小寫十六進位 HMAC-SHA256 `appsecret_proof`，並將 `/me` 的 `id`（App-Scoped User ID）映射為 `Claims.Subject`。BDD 以行程內的假 OIDC 提供者簽發真實簽章的 `id_token`（含 LINE `ES256`＋`id_token_key_type=JWK` 與 Apple `form_post`＋ES256 `client_secret` JWT 驗證），Facebook 則以獨立的行程內 `FakeFacebookProvider` 模擬純 OAuth 2.0 換票與 Graph API `/me`（含 `appsecret_proof` 驗證），走完整 HTTP 流程。
3. **自動綁定只在兩邊 Email 都已驗證時發生**：提供者回報 `email_verified` 且本站會員 Email 也已驗證才綁定。**Microsoft、LINE 與 Facebook 的 email 一律視為未驗證**（Microsoft 無法確認已驗證，避免帳號預先佔用攻擊；LINE `id_token` 不含 `email_verified` claim；Facebook Graph API `/me` 不含 `email_verified` 且 Email 不穩定，不推定已驗證），永不自動綁定；**Apple 的 `email_verified == true`（相容字串 `"true"` 與布林）視為已驗證（含 Private Relay Email，新建會員 Email 標記為已驗證），但 `is_private_email == true` 的 Private Relay Email 永不自動綁定既有會員**，僅非隱藏信箱且已驗證時允許自動綁定；Email 比對不分大小寫，多筆符合或同提供者已綁定其他 `sub` 時一律要求先登入再綁定；被鎖定、停權的同 Email 會員在綁定前就拒絕。（註：鎖定部分已由 [ADR-0015](./0015-login-backoff-replaces-lockout.md) 取代；退避或停用密碼的會員仍可自動綁定並登入，只有停權與未啟用會被拒。）
4. **新使用者自動建立無密碼會員**（`password_hash` 可為空）；提供者的 Email 未驗證時建立會員但標記 Email 未驗證；拿不到可用 Email 時走補填流程（15 分鐘單次票證＋綁定發起瀏覽器的 HttpOnly Cookie＋Email 驗證碼）。
5. **社群登入仍須通過會員自己開啟的二階段驗證**，信任裝置規則不變；社群登入不能成為繞過 2FA 的後門。
6. **無密碼會員的敏感操作一律回 400 `password-not-set`**（不計失敗、不鎖定），引導先以 Email 驗證碼設定密碼；設定密碼後的其他規則完全不變，並使其他 Session 與 Token 失效。
7. **解除綁定需要目前密碼，並採軟刪除**：因為一定要有密碼，解除後必定還能用密碼登入，所以沒有「唯一登入方式」的 409。軟刪除（`unlinked_at`）保留（提供者, `sub`）的紀錄：同一個社群帳號之後登入只會得到 `link-required`，不會自動綁回、也不會建立新會員（否則解除形同無效）；已登入的會員可在綁定流程重新啟用或轉移該身分。（會員, 提供者）對未解除的列唯一。
8. **綁定流程**：已登入會員導向提供者，回呼時目前登入的會員必須與發起的會員相同才綁定；已被使用或同提供者重複導回 `already-linked`。
9. **提供者端帳號刪除／撤銷通知評估**：
   - **Apple（Server-to-Server Notification）**：本階段僅提供 Web 瀏覽器 Sign in with Apple，非原生 iOS App，無 App Store Review 強制要求；因此不實作 S2S Notification Endpoint（`consent-revoked`、`account-delete`、`email-disabled`、`email-enabled`），留待未來上架原生 iOS App 或需要即時同步提供者端撤銷事件時另立工單。
   - **Facebook（Data Deletion / Deauthorize Callback）**：Meta App Live Mode 允許以靜態「資料刪除指示網址（Data Deletion Instructions URL）」滿足審查要求（引導會員至會員中心解除 Facebook 綁定或聯絡客服）；因此本階段不實作 `signed_request` 資料刪除／取消授權回呼端點，留待未來有自動同步 Meta 端撤銷／刪帳需求時另立獨立工單。

## 後果 (Consequences)

- 正面：社群身分無法靠 Email 搶佔既有帳號；沒有密碼的會員不會被鎖在敏感操作之外；解除綁定真的讓該社群帳號失去進入權；Apple `form_post` 採同站 `303` 跳轉完成，不犧牲全站 `SameSite=Lax` CSRF 防護；Facebook 採可設定版本之單一純 OAuth 2.0 路徑並強制附帶 `appsecret_proof`，不受 OpenIddict 內建舊版 Graph API 限制。
- 代價：Microsoft、LINE、Facebook 與 Apple Private Relay Email 登入同 Email 的既有會員必須先以原方式登入再手動綁定；無密碼會員要多一步設定密碼才能解除綁定、改 Email 等；Apple 回呼多一次同站 `303` 跳轉與短效資料表清理；Facebook 因無 `id_token` 而於登入時多一次伺服器端 Graph API `/me` 呼叫。
- 既定五家提供者（Google、Microsoft、LINE、Apple、Facebook）之設計與擴充模式皆已定案，後續若再新增其他 OIDC 或純 OAuth 2.0 提供者，可直接沿用本決策之設定與測試接縫。
