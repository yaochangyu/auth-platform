Feature: 信任此裝置
  身為已啟用二階段驗證的會員
  我希望通過第二因子時可以信任目前的裝置 30 天
  以便常用裝置不必每次都輸入驗證碼

  # 通過第二步時 trustDevice=true：伺服器端建立信任記錄（只存雜湊）並發獨立的 trusted_device Cookie（HttpOnly、SameSite=Lax、Path=/api/v1/auth、30 天、不續期）。
  # 登入第一步帶有效 Cookie 且密碼正確 → 視同未啟用 2FA 直接登入；Cookie 無效／過期／別人的／已被清除 → 照常 202。
  # 清除全部信任記錄：改密碼、重設密碼、登出所有裝置、最後一種第二因子解除（2FA 完全關閉）；只解除其中一種不清除。
  # 時間門檻測前後各一點（剛好整點因 FakeTimeProvider 精度不穩，不測）。OAuth 授權流程銜接留給 #77。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "trust@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "trust@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "trust@example.com" 的第二因子設定為 "只有 Authenticator"

  Scenario: 勾選信任此裝置：發出長效 HttpOnly Cookie，資料庫只存雜湊
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    Then 回應狀態碼應為 200
    And 回應應發放信任裝置 Cookie，HttpOnly、SameSite=Lax、路徑 "/api/v1/auth"、效期 30 天
    And 資料庫中會員 "trust@example.com" 應有 1 筆信任裝置記錄，且只存雜湊

  Scenario: 沒有勾選就不發 Cookie、不留記錄
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "trust@example.com" 以票證與目前的驗證碼完成登入
    Then 回應狀態碼應為 200
    And 回應不應發放信任裝置 Cookie
    And 資料庫中會員 "trust@example.com" 應有 0 筆信任裝置記錄，且只存雜湊

  Scenario: 第二步失敗不會建立信任記錄
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    When 會員 "trust@example.com" 以票證與驗證碼 "000000" 並勾選信任此裝置完成登入
    Then 回應狀態碼應為 400
    And 回應不應發放信任裝置 Cookie
    And 資料庫中會員 "trust@example.com" 應有 0 筆信任裝置記錄，且只存雜湊

  Scenario: 帶著信任裝置 Cookie 登入：不必第二因子，直接建立 Session
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    And 回應應發放 Session Cookie
    And 該 Session Cookie 呼叫取得個人檔案 API 應回應 200
    And 回應不應發放信任裝置 Cookie
    And 會員 "trust@example.com" 的登入紀錄中應有 1 筆成功且登入方式為 "trusted-device" 的紀錄
    And 會員 "trust@example.com" 的登入紀錄中應有 1 筆成功且登入方式為 "two-factor" 的紀錄

  Scenario: 沒帶 Cookie 照常要第二因子
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202

  Scenario Outline: 信任 30 天，到期後須重新驗證
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 時間經過 <秒> 秒
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 <狀態>

    Examples:
      | 秒      | 狀態 |
      | 2591999 | 200  |
      | 2592001 | 202  |

  Scenario: 30 天固定從建立起算，不因中途用信任登入而續期
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 時間經過 1296000 秒
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    When 時間經過 1296001 秒
    And 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202

  Scenario: 偽造的 Cookie 無效
    When 會員 "trust@example.com" 帶著偽造的信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202

  Scenario: 別的會員的信任 Cookie 無效
    Given 系統有一名狀態為 "Active" 的會員 "trust-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "trust-other@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "trust-other@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "trust-other@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust-other@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "trust@example.com" 帶著會員 "trust-other@example.com" 的信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202

  Scenario: 帶著信任 Cookie 但密碼錯誤：仍是 401 並計入失敗
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "Wrong-P@ssw0rd!" 登入第一步
    Then 回應狀態碼應為 401
    And 會員 "trust@example.com" 的失敗次數應為 1

  Scenario: 帶著信任 Cookie 且密碼正確時，失敗次數歸零
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 會員 "trust@example.com" 以密碼 "Wrong-P@ssw0rd!" 登入第一步
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    And 會員 "trust@example.com" 的失敗次數應為 0

  Scenario: 退避等待中即使帶著信任 Cookie 也回 429
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 會員 "trust@example.com" 以錯誤密碼連續 4 次登入第一步
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 429

  Scenario: 停權會員即使帶著信任 Cookie 也不能登入
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 會員 "trust@example.com" 已被停權
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 403

  Scenario Outline: 改密碼、重設密碼、登出所有裝置都會清除該會員全部信任記錄，不影響別人
    Given 系統有一名狀態為 "Active" 的會員 "trust-other@example.com"，密碼為 "P@ssw0rd2026!"
    And 會員 "trust-other@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "trust-other@example.com" 的第二因子設定為 "只有 Authenticator"
    And 會員 "trust-other@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust-other@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 時間經過 30 秒
    And 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 資料庫中會員 "trust@example.com" 應有 2 筆信任裝置記錄，且只存雜湊
    When 會員 "trust@example.com" <動作>
    And 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "<新密碼>" 登入第一步
    Then 回應狀態碼應為 202
    And 資料庫中會員 "trust@example.com" 應有 0 筆信任裝置記錄，且只存雜湊
    And 資料庫中會員 "trust-other@example.com" 應有 1 筆信任裝置記錄，且只存雜湊

    Examples:
      | 動作                                         | 新密碼            |
      | 改密碼為 "BrandN3wP@ss2026!"                 | BrandN3wP@ss2026! |
      | 以密碼重設流程將密碼改為 "BrandN3wP@ss2026!" | BrandN3wP@ss2026! |
      | 以密碼 "P@ssw0rd2026!" 登出所有裝置          | P@ssw0rd2026!     |

  Scenario: 關閉 2FA 後清除信任記錄；重新啟用 2FA 後舊 Cookie 仍然無效
    Given 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    And 時間經過 30 秒
    And 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 與目前的驗證碼關閉二階段驗證
    And 會員 "trust@example.com" 已啟用 Authenticator
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 202
    And 資料庫中會員 "trust@example.com" 應有 0 筆信任裝置記錄，且只存雜湊

  Scenario: 只解除其中一種第二因子、另一種仍在時，不清除信任記錄
    Given 會員 "trust@example.com" 已綁定 Email 驗證碼
    And 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 登入第一步
    And 會員 "trust@example.com" 以票證與目前的驗證碼並勾選信任此裝置完成登入
    When 會員 "trust@example.com" 以密碼 "P@ssw0rd2026!" 與第 1 組復原碼 "解除 Email 驗證碼"
    Then 回應狀態碼應為 204
    And 會員 "trust@example.com" 的二階段驗證狀態應為 Authenticator "已綁定"、Email 驗證碼 "未綁定"、只綁 Email 驗證碼 "否"、剩餘 9 組復原碼
    When 會員 "trust@example.com" 帶著信任裝置 Cookie 以密碼 "P@ssw0rd2026!" 登入第一步
    Then 回應狀態碼應為 200
    And 資料庫中會員 "trust@example.com" 應有 1 筆信任裝置記錄，且只存雜湊
