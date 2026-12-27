# 手機號碼與簡訊 SMS OTP 驗證規格（已實作，#21）

**交付目標：**
為平台（Web 與 Native App）擴充手機號碼驗證通道。會員於完成註冊設定密碼時可選填手機號碼，並透過 6 碼簡訊 OTP 驗證綁定；登入端點支援以「Email 或 手機號碼（已驗證）」雙軌識別。驗證簡訊建立頻率限制（Rate Limiting）防範簡訊轟炸與撞庫攻擊。

**狀態：**
已實作（#21；實作採用 `sms_otps` 資料表與直接派發，未採用下方原規劃的 `sms_outbox_messages` 表與 `SmsDispatchWorker`）。

## 原規劃與實作差異（已實作）

- [x] **資料庫 Schema 擴充 (EF Core Migration)**：
  - `members.phone_number` (string, nullable, 建立唯一索引 Unique Index)
  - `members.phone_verified_at` (DateTimeOffset, nullable)
- [ ] **SMS 發送基礎設施 (Transactional Outbox)**（未採用，改用 `sms_otps` 表與直接派發）：
  - 建立 `sms_outbox_messages` 表與專屬簡訊派發服務（`SmsDispatchWorker`）
  - 介接外部電信簡訊閘道（SMS Gateway）
- [x] **OTP 驗證邏輯與快取防護**：
  - 實作 6 碼短效數字 OTP 產生、SHA-256 雜湊儲存
  - 5 分鐘有效期限（TTL）、最多嘗試 5 次驗證失敗即作廢
- [x] **API 端點實作**：
  - `POST /api/v1/auth/send-sms-otp`（含 IP 與手機號碼發送頻率限制）
  - `POST /api/v1/auth/verify-phone`（校驗 OTP 並標記手機已驗證）
- [x] **既有端點擴充**：
  - `POST /api/v1/auth/register/complete`：支援選填手機號碼（未驗證手機不獨占且不可用於登入，須經 `PUT /api/v1/member/phone` 驗證綁定）
  - `POST /api/v1/auth/login`：支援「Email 或 手機號碼」自動判斷雙軌登入
- [x] **前端整合 (Web & App)**：
  - 整合手機號碼國際區碼/格式輸入元件
  - 60 秒倒數發送與 OTP 驗證輸入框
- [x] **品質保證**：
  - 編寫 BDD 測試案例經使用者審查後，完成 WebApplicationFactory + Testcontainers 整合測試
