# 首次啟動建立第一位平台管理員

## 問題
全新部署沒有任何 `role=admin` 的會員時，只能手動改資料庫指定管理員。需要讓部署者在首次啟動後，自行建立第一位平台管理員。

## 決策
- 開放條件：資料庫沒有任何 `role=admin` 的會員（即使已有一般會員）。
- 身分：沿用 `role=admin`，不新增超級管理員角色。
- 入口：設定頁在 `admin-web`，API 由 `identity-api` 提供。
- 啟動權杖：無管理員時 `identity-api` 每次啟動產生新的一次性權杖，印在容器日誌，只存記憶體，建立成功即失效。僅支援單一實例。
- 新帳號：免 Email 驗證，直接 Active；不強制 2FA。
- Email 已註冊（不分大小寫）：驗證該會員密碼後升級為 admin，不覆蓋密碼。
- 升級時刷新 `SecurityStamp` 並撤銷該會員所有既有 Session，須重新登入。
- 稽核：寫入管理後台可查的 Audit Log（時間、Email、來源 IP、新建或升級），不含權杖與密碼。
- 移除 `DemoAdminSeeder` 與 `Auth__SeedAdmin*` 設定；`demo-hub` 的管理員帳密區塊改為引導到初始設定頁。

## 行為細節
1. 建立成功後導到登入頁，不自動登入。
2. 密碼規則比照一般註冊；權杖與密碼嘗試需限流。
3. 同時送出多個請求時只有一個成功。
4. 升級未驗證 Email 的會員時一併標為已驗證並啟用；停權帳號拒絕升級。
5. 沒有密碼的社群登入會員不能直接升級，需先設定密碼或改用其他 Email。
6. 管理員全部被移除後，重啟服務會重新開放設定頁。
7. 手動改資料庫指定管理員的方式保留。

## 驗收條件
- [ ] 無管理員時，開啟管理後台會導到初始設定頁；有管理員時設定頁與 API 皆不可用。
- [ ] 權杖錯誤或缺少時拒絕，不建立任何資料。
- [ ] 新 Email 可建立 Active 管理員並登入管理後台。
- [ ] 既有會員以正確密碼升級；密碼錯誤、停權、無密碼會員皆拒絕。
- [ ] 升級後該會員原有的登入全部失效；密碼錯誤時不受影響。
- [ ] 併發請求只產生一位管理員。
- [ ] 成功後寫入 Audit Log。
- [ ] demo 環境不再自動建立 `admin@demo.local`。

## 工作項目
- OpenAPI（API First）：`docs/specs/identity-api-v1.yaml`
- BDD（WebApplicationFactory + Testcontainers），實作前先審查
- `identity-api`、`admin-web`、`demo-hub`
- 文件：`CONTEXT.md` 的 Administrator 定義、`docs/state-machines.md` 與產圖腳本、`docs/oauth-e2e-verification.md`，再跑 `npm run docs:build`

---
Issue: https://github.com/yaochangyu/auth-platform/issues/107
