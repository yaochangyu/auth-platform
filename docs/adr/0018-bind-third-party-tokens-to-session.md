# 0018. 第三方 Token 綁定會員 Session

- **狀態 (Status)**: 已接受 (accepted, #119，2026-12-25)；部分取代 [ADR-0012](./0012-two-factor-and-server-side-sessions.md) §4。已實作（#122）
- **日期 (Date)**: 2026-12-24

## 背景脈絡 (Context)

ADR-0012 只讓第一方 Token 帶 `sid`；第三方 Token 與 Session 無關，單機登出不撤銷。#119 要求同一瀏覽器同時只登入一個帳號。不綁定 Session，切換帳號後第三方仍可持舊身分的 Refresh Token 繼續換票。

## 決策 (Decision)

第三方 Token 也綁定授權當下的會員 Session；登出或切換帳號撤銷 Session 後即失效。

| ADR-0012 原條文 | 修訂 |
|---|---|
| 第三方 token 不帶 `sid` | 帶 `sid`（Authorization Code、Refresh Token、Access Token；ID Token 不含） |
| 單機登出不撤銷第三方 token | 由該 Session 授權出去的第三方 Token 一併失效 |
| 沒有 `sid` 的 Refresh Token 一律放行 | 拒絕，重新授權 |
| UserInfo 不檢查 Session | 檢查 |

適用所有帳號。Session 過期同樣使第三方 Token 失效，第三方換票視為 Session 活動。Session Cookie 效期維持 14 天。

不變：登出所有裝置、改密碼、重設密碼時依會員撤銷第三方 Token；同意紀錄（Permanent Authorization）不因登出而刪除；`client_credentials` 沒有會員，不受影響。

## 後果 (Consequences)

- `offline_access` 不再代表長期授權：最長到 Session 的 30 天絕對上限；到期、登出、切換帳號後須重新授權。同意畫面與開發者文件要改。
- 單機登出的影響範圍擴大到該瀏覽器授權過的第三方。
- 立即失效的只有換票、UserInfo 與 member-api。只驗 JWT 的資源伺服器要等 Access Token 到期（15 分鐘，加 `ClockSkew`）。
- 第三方自己的登入 Session 不受本平台控制；平台沒有 end-session 或 back-channel logout。
- 升版時既有第三方使用者需重新登入。
- 接受的限制：Cookie 過期（瀏覽器 14 天沒活動）但 Session 因第三方換票仍有效時，切換帳號撤不到舊 Session，舊身分的第三方 Token 最長留到 30 天上限。
- 接受的限制：同一會員在同一瀏覽器重複登入不撤銷舊 Session，之後登出或切換帳號只撤銷目前這個；舊 Session 授權的 Token 最長留到其 30 天上限（#135 減少重複登入的發生）。

## 替代方案

- 只定義為「新授權拿到目前身分」：第三方仍持續持有舊身分。
- 切換時依 `sub` 撤銷舊帳號的第三方 Token：影響該帳號所有裝置。
