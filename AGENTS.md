# AGENTS.md

給接手此專案的 AGENT。開發規範見 [`CLAUDE.md`](CLAUDE.md)（所有回覆使用台灣用語的繁體中文）。

## 目前進度

### 社群登入（SSO）：5 家完成 2 家

| 提供者 | 狀態 |
|---|---|
| Google | ✅ 已完成 |
| Microsoft | ✅ 已完成（email 一律視為未驗證，永不自動綁定） |
| LINE | ⬜ 未做 |
| Apple | ⬜ 未做 |
| Facebook | ⬜ 未做 |

- 工單 #97 到 #106 皆已完成、推送並留言（未關閉）。
- 接手前先讀 [`docs/social-login-progress.md`](docs/social-login-progress.md)：含完成度、加新提供者的步驟、已定的設計決策（不要重新討論）與待決事項。
- 相關文件：[`docs/specs/social-login-spec.md`](docs/specs/social-login-spec.md)、[`docs/adr/0014-social-login-identity-and-linking.md`](docs/adr/0014-social-login-identity-and-linking.md)。
- 已決定並完成：密碼登入停用中仍可發起綁定（#112）；停權由既有檢查擋下。

### OpenLDAP 員工帳號（#119）

- #120 部署與 .NET on Linux 驗證、#124（停權與連帶斷路）、#125（`identity-api` 連接 OpenLDAP 登入、改密碼、Email 不分大小寫全域唯一、OIDC `account_type`）、#126（LDAP 改密碼、到期與自助重設畫面）、#141（`member-web` 員工限制、Email 驗證提示與 `two-factor-required` 導向）、#127（建立員工帳號與作廢佔用 Email）與 #128（LDAP 重設密碼、停權同步、改員工 Email 與定期比對）皆已完成。
- #125 接手／參考 [`docs/specs/openldap-integration.md`](docs/specs/openldap-integration.md) 的 §4.1、§8 與 §14 結果（`LDAP_OPT_RESTART`、整個 LDAP 操作自設期限、`Ldap__ServicePasswordFile`）。

### 近期已完成與待接續

- **登出失敗處理（#196）**：已完成並關單（`developer-web`、`admin-web`、`member-web` 斷線／5xx 留在原頁顯示錯誤，`401` 視為已無會話正常導出）。
- **第三方會員資料欄位授權（#197～#201）**：已完成並關單（規格見 [`docs/specs/third-party-member-field-consent.md`](docs/specs/third-party-member-field-consent.md)）。
- **⬜ 待開工 — #192（開發者後台補齊規格功能：會員授權數、端點與範例碼、憑據變更歷史）**：已完成需求對齊（路線 B 裁定寫於 #192 留言，並已標記 `ready-for-agent`），待額度充裕時直接開 worktree 依工單流程實作。

## 更新規則

完成一個階段的工作後，更新本節與 `docs/social-login-progress.md`，並一起提交。不要把進度只存在 AGENT 的個人記憶。
