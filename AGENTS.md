# AGENTS.md

給接手此專案的 AGENT。開發規範見 [`CLAUDE.md`](CLAUDE.md)（所有回覆使用台灣用語的繁體中文）。

## 進度與交接

工單進度與狀態一律查 [GitHub Issues](https://github.com/yaochangyu/auth-platform/issues)（操作方式見 [`docs/agents/issue-tracker.md`](docs/agents/issue-tracker.md)），本檔不記錄。以下只放接手時要讀的文件。

### 社群登入（SSO）

- 接手前先讀 [`docs/social-login-progress.md`](docs/social-login-progress.md)：含各提供者完成度、加新提供者的步驟、已定的設計決策（不要重新討論）與待決事項。
- 相關文件：[`docs/specs/social-login-spec.md`](docs/specs/social-login-spec.md)、[`docs/adr/0014-social-login-identity-and-linking.md`](docs/adr/0014-social-login-identity-and-linking.md)。

### OpenLDAP 員工帳號

- 接手前先讀 [`docs/specs/openldap-integration.md`](docs/specs/openldap-integration.md) 的 §4.1、§8 與 §14（`LDAP_OPT_RESTART`、整個 LDAP 操作自設期限、`Ldap__ServicePasswordFile`）。

## 更新規則

- 不要在本檔寫工單進度或工單狀態（會過時），進度記在 GitHub Issues。
- 規格與決策寫進 `docs/specs/`、`docs/adr/`；社群登入的完成度與交接資訊更新 `docs/social-login-progress.md`，隨該次工作一起提交。
- 不要把交接資訊只存在 AGENT 的個人記憶。
