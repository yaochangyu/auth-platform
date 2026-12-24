Feature: 密碼 180 天到期須變更
  身為平台
  我希望有密碼的會員定期變更密碼
  同時在到期前提醒、到期後讓會員當場改完就能登入

  # 規格：docs/specs/password-policy.md（#113）。到期時間＝最後一次設定密碼 + 180 天。
  # 「密碼已於 N 天前設定」直接回填 password_changed_at，不推進時鐘（避免 Session 一併過期）。

  Background:
    Given 初始化測試伺服器

  Scenario Outline: 到期前 14 天起登入回應帶到期時間
    Given 有密碼的會員 "exp-warn-<天>@example.com"，密碼已於 <天> 天前設定
    When 該會員以正確密碼登入
    Then 回應狀態碼應為 200
    And 回應的 passwordExpiresAt 應<結果>

    Examples:
      | 天  | 結果                     |
      | 165 | 為 null                  |
      | 166 | 為設定時間加 180 天      |
      | 179 | 為設定時間加 180 天      |

  Scenario: 滿 180 天後密碼登入被擋並取得變更票證
    Given 有密碼的會員 "exp-block@example.com"，密碼已於 180 天前設定
    When 該會員以正確密碼登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 回應應帶有 changeToken
    And 回應不應發給 Session Cookie
    And 該會員應有 1 筆原因 "password-expired"、方式 "password" 的到期登入紀錄

  Scenario: 密碼錯誤時不透露已到期
    Given 有密碼的會員 "exp-wrong@example.com"，密碼已於 200 天前設定
    When 該會員以錯誤密碼登入
    Then 回應狀態碼應為 401
    And 回應不應帶有 changeToken

  Scenario: 以票證設定新密碼後直接登入並重新起算
    Given 有密碼的會員 "exp-change@example.com"，密碼已於 181 天前設定
    And 該會員另有一個有效的舊 Session
    And 該會員以正確密碼登入並取得變更票證，returnUrl 為 "/account"
    When 以變更票證設定新密碼
    Then 回應狀態碼應為 200
    And 回應的 returnUrl 應為 "/account"
    And 回應應發給 Session Cookie
    And 舊 Session 應已失效
    And 該會員以新密碼登入應回應 200 且 passwordExpiresAt 為 null

  Scenario: 票證沿用舊密碼被拒但仍可再用
    Given 有密碼的會員 "exp-reuse@example.com"，密碼已於 181 天前設定
    And 該會員以正確密碼登入並取得變更票證
    When 以變更票證設定與目前相同的密碼
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    When 以變更票證設定新密碼
    Then 回應狀態碼應為 200

  Scenario: 以票證設定新密碼不可沿用前 3 次密碼
    Given 有密碼的會員 "exp-history@example.com"，密碼已於 10 天前設定
    And 該會員已依序變更過 3 次密碼
    And 該會員的密碼改為已於 181 天前設定
    And 該會員以正確密碼登入並取得變更票證
    When 以變更票證設定第一次用過的密碼
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    When 以變更票證設定新密碼
    Then 回應狀態碼應為 200
    And 該會員的密碼歷史應有 3 筆

  Scenario: 同一票證並行送出只成功一次
    Given 有密碼的會員 "exp-race@example.com"，密碼已於 181 天前設定
    And 該會員以正確密碼登入並取得變更票證
    When 以同一變更票證同時送出 5 次不同的新密碼
    Then 應恰好 1 次回應 200，其餘回應 401

  Scenario: 有密碼但沒有起算時間時以建立時間起算
    Given 有密碼的會員 "exp-null@example.com"，沒有起算時間且建立於 181 天前
    When 該會員以正確密碼登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

  Scenario: 信任裝置在到期後登入仍被擋
    Given 有密碼且已啟用 Authenticator 的會員 "exp-trusted@example.com"，密碼已於 10 天前設定
    And 該會員已通過第二因子並信任此裝置
    And 該會員的密碼改為已於 181 天前設定
    When 該會員在信任裝置上以正確密碼登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 回應不應發給 Session Cookie

  Scenario Outline: 到期期間密碼登入的 Session 不可執行敏感操作
    Given 有密碼的會員 "exp-sensitive-<序>@example.com"，密碼已於 10 天前設定
    And 該會員已登入
    And 該會員的密碼改為已於 180 天前設定
    When 該會員嘗試 "<操作>"
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"

    Examples:
      | 序 | 操作                   |
      | 1  | 變更 Email             |
      | 2  | 變更手機               |
      | 3  | 設定 Authenticator     |
      | 4  | 啟用 Authenticator     |
      | 5  | 寄送 Email 驗證碼      |
      | 6  | 啟用 Email 二階段驗證  |
      | 7  | 解除 Email 二階段驗證  |
      | 8  | 重新產生復原碼         |
      | 9  | 關閉二階段驗證         |
      | 10 | 解除社群綁定           |

  Scenario: 到期期間發起社群綁定導向強制變更頁
    Given 初始化啟用 Google 社群登入的測試伺服器
    And 有密碼的會員 "exp-link@example.com"，密碼已於 10 天前設定
    And 該會員已登入
    And 該會員的密碼改為已於 180 天前設定
    When 該會員發起 Google 社群綁定
    Then 回應狀態碼應為 302
    And 導向的網址路徑應為密碼到期頁

  Scenario Outline: 失效的票證不可使用
    Given 有密碼的會員 "exp-token-<序>@example.com"，密碼已於 181 天前設定
    And 該會員以正確密碼登入並取得變更票證
    And <事件>
    When 以變更票證設定新密碼
    Then 回應狀態碼應為 401
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-change-token-invalid"

    Examples:
      | 序 | 事件                               |
      | 1  | 時間經過 10 分鐘                   |
      | 2  | 該票證已成功使用過                 |
      | 3  | 該會員再次登入取得另一張變更票證   |
      | 4  | 該會員已用忘記密碼重設密碼         |
      | 5  | 到期情境的會員已被停權             |
      | 6  | 到期情境的會員密碼登入已停用       |
      | 7  | 該會員已登出所有裝置               |

  Scenario: 啟用 2FA 的會員須先通過第二因子才取得票證
    Given 有密碼且已啟用 Authenticator 的會員 "exp-2fa@example.com"，密碼已於 181 天前設定
    When 該會員以正確密碼登入
    Then 回應狀態碼應為 202
    When 該會員提交正確的第二因子並勾選信任此裝置
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-expired"
    And 回應應帶有 changeToken
    And 回應不應發給 Session Cookie
    And 該會員的信任裝置應有 0 筆

  Scenario: 忘記密碼重設可解除到期
    Given 有密碼的會員 "exp-forgot@example.com"，密碼已於 181 天前設定
    And 該會員取得重設密碼權杖
    When 以該權杖重設密碼為新密碼
    Then 該會員以新密碼登入應回應 200 且 passwordExpiresAt 為 null

  Scenario: 改密碼重新起算
    Given 有密碼的會員 "exp-restart@example.com"，密碼已於 170 天前設定
    And 該會員已登入
    When 該會員變更密碼
    Then 該會員的密碼狀態 expiringSoon 應為 false

  Scenario: 只用社群登入的會員沒有到期問題
    Given 初始化啟用 Google 社群登入的測試伺服器
    And 一名 400 天前以社群登入建立且沒有密碼的會員已登入
    When 查詢密碼狀態
    Then 回應狀態碼應為 200
    And 密碼狀態應為沒有密碼、未到期且不需變更

  Scenario: 首次設定密碼後起算 180 天
    Given 初始化啟用 Google 社群登入的測試伺服器
    And 一名 400 天前以社群登入建立且沒有密碼的會員已登入
    When 該會員以 Email 驗證碼設定密碼
    Then 該會員的密碼到期時間應為現在加 180 天

  Scenario: 社群登入不受到期影響
    Given 初始化啟用 Google 社群登入的測試伺服器
    And 有密碼且綁定社群帳號的會員，密碼已於 200 天前設定
    When 該會員以社群帳號登入
    Then 應建立 Session
    And 密碼狀態應為已到期但不需變更
    And 該 Session 可以執行敏感操作

  Scenario: 社群登入後通過第二因子也不受到期影響
    Given 初始化啟用 Google 社群登入的測試伺服器
    And 有密碼、綁定社群帳號且啟用 Authenticator 的會員，密碼已於 200 天前設定
    When 該會員以社群帳號登入並通過第二因子
    Then 回應狀態碼應為 200
    And 密碼狀態應為已到期但不需變更

  Scenario: 第三方 Bearer Token 不可查詢密碼狀態
    Given 授權中心已為一名會員簽發含 profile 範疇的 Bearer Token
    When 以該 Bearer Token 查詢密碼狀態
    Then 回應狀態碼應為 403
    And 錯誤標題應含 "不允許存取"

  Scenario: 既有帳號從上線日起算
    Given 資料庫停在本功能之前的版本，且有一名有密碼、一名密碼為空字串與一名沒有密碼的會員
    When 套用本功能的資料庫 migration
    Then 有密碼會員的 password_changed_at 應為 migration 執行時間
    And 沒有密碼與空字串會員的 password_changed_at 應為 null
