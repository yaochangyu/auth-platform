Feature: 同一瀏覽器同時只登入一個帳號
  身為在共用瀏覽器切換帳號的會員
  我希望登入另一個帳號時，前一個帳號的 Session 立即被撤銷
  以便前一個身分的網頁與第三方應用程式不能繼續使用

  # 規格 openldap-integration.md §5.2。只在新登入完全成功時撤銷；同一會員重新登入不撤銷。
  # 「瀏覽器 X」代表同一個 Cookie 容器：後續登入請求會帶著先前收到的 Session Cookie。
  # 社群登入的切換情境在 Social/SocialLoginReturning.feature。

  Background:
    Given 初始化 Auth Server 測試伺服器
    And 會員甲已在瀏覽器 X 登入

  Scenario: 以密碼登入另一個帳號，撤銷前一個 Session
    When 會員乙在瀏覽器 X 以密碼登入
    Then 回應狀態碼應為 200
    And 會員甲在瀏覽器 X 的 Session 應已撤銷
    And 會員乙應有 1 筆有效 Session

  Scenario: 切換帳號後，舊身分的第三方與第一方 Token 失效
    Given 會員甲已授權第三方應用程式並取得 Token
    And 會員甲已授權第一方應用程式並取得 Token
    When 會員乙在瀏覽器 X 以密碼登入
    Then 會員甲的第三方與第一方 Refresh Token 續約皆應回 400 "invalid_grant"
    And 會員甲的第三方 Access Token 呼叫 UserInfo 應回 401

  Scenario: 只撤銷這個瀏覽器的 Session，前一個帳號的其他裝置不受影響
    Given 會員甲另在瀏覽器 Y 登入
    When 會員乙在瀏覽器 X 以密碼登入
    Then 會員甲在瀏覽器 Y 的 Session 應仍有效

  Scenario: 同一會員重新登入不撤銷原 Session
    Given 會員甲已授權第三方應用程式並取得 Token
    When 會員甲在瀏覽器 X 以密碼登入
    Then 會員甲應有 2 筆有效 Session
    And 會員甲的第三方 Refresh Token 續約應回 200

  Scenario Outline: 新登入沒有完全成功時，舊登入不動
    Given 會員乙<狀態>
    When 會員乙在瀏覽器 X <嘗試>
    Then 回應狀態碼應為 <狀態碼>
    And 會員甲在瀏覽器 X 的 Session 應仍有效

    Examples:
      | 狀態             | 嘗試           | 狀態碼 |
      | 為一般會員       | 以錯誤密碼登入 | 401    |
      | 已啟用二階段驗證 | 以密碼登入     | 202    |
      | 密碼已到期       | 以密碼登入     | 403    |

  Scenario Outline: 第二步完成登入時才撤銷前一個 Session
    Given 會員乙<狀態>
    And 會員乙在瀏覽器 X 以密碼登入
    When 會員乙在瀏覽器 X <完成步驟>
    Then 回應狀態碼應為 200
    And 會員甲在瀏覽器 X 的 Session 應已撤銷

    Examples:
      | 狀態             | 完成步驟           |
      | 已啟用二階段驗證 | 完成第二因子驗證   |
      | 密碼已到期       | 完成到期密碼變更   |

  Scenario: Session Cookie 效期維持 14 天
    When 會員乙在瀏覽器 X 以密碼登入
    Then Session Cookie 的到期時間應為登入後 14 天

  Scenario: 邊界限制：Cookie 已過期後切換帳號，撤不到仍由第三方換票維持的舊 Session
    Given 會員甲已授權第三方應用程式並取得 Token
    And 授權伺服器時間經過 10 天
    And 會員甲的第三方以 Refresh Token 續約
    And 授權伺服器時間經過 5 天
    And 瀏覽器 X 的 Session Cookie 已過期而不再送出
    When 會員乙在瀏覽器 X 以密碼登入
    Then 會員甲的第三方 Refresh Token 續約應回 200

  Scenario: 資料庫帳號與 LDAP 員工帳號在同一瀏覽器切換登入，前一個 Session 立即撤銷
    Given 會員甲已授權第三方應用程式並取得 Token
    And 會員甲已授權第一方應用程式並取得 Token
    And 另有一名 Active 的 LDAP 員工在目錄中密碼為 "Ld@pPass2026!"
    When 該 LDAP 員工在瀏覽器 X 以 LDAP 密碼登入
    Then 回應狀態碼應為 200
    And 會員甲在瀏覽器 X 的 Session 應已撤銷
    And 會員甲的第三方與第一方 Refresh Token 續約皆應回 400 "invalid_grant"
