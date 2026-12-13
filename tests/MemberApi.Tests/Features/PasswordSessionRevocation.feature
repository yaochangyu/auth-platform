Feature: 改密碼與重設密碼時撤銷 Session
  身為擔心帳號被盜用的會員
  我希望改密碼時其他裝置的登入被撤銷、重設密碼時所有裝置的登入都被撤銷
  以便被盜用的登入無法延續，且我在操作的這台裝置不必重新登入

  # 「有效 Session」的定義同 Sessions.feature。
  # 兩種情境本來就會因安全戳記更新讓舊 Cookie 失效（ADR-0002），
  # 這裡額外驗證伺服器端 Session 紀錄本身也被撤銷，供裝置清單與行動端 sid 使用。
  # 「裝置 A／B 的 Session」以各自 Cookie 內的 Session 識別碼對應，不依建立順序判斷。

  Background:
    Given 初始化測試伺服器

  Scenario: 變更密碼後撤銷其他裝置的 Session，目前這台沿用原 Session
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以舊密碼 "P@ssw0rd2026!" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫變更密碼 API
    Then 回應狀態碼應為 200
    And 該會員共有 2 筆 Session 紀錄
    And 該會員應有 1 筆有效 Session
    And 「裝置 A」的 Session 應仍有效
    And 「裝置 B」的 Session 紀錄應已記錄撤銷時間
    And 使用者攜帶回應中重新發行的 Session Cookie 呼叫取得個人檔案 API 應成功

  Scenario: 變更密碼時舊密碼錯誤，不撤銷任何 Session
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以舊密碼 "WrongOld@1" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫變更密碼 API
    Then 回應狀態碼應為 401
    And 該會員應有 2 筆有效 Session

  Scenario: 變更密碼只撤銷自己的 Session，不影響其他會員
    Given 另一位會員已成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    When 使用者攜帶「裝置 A」的 Session Cookie 以舊密碼 "P@ssw0rd2026!" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫變更密碼 API
    Then 回應狀態碼應為 200
    And 該會員應有 1 筆有效 Session
    And 另一位會員應仍有 1 筆有效 Session

  Scenario: 重設密碼後撤銷該會員全部 Session，且不影響其他會員
    Given 另一位會員已成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 使用者已於「裝置 B」以相同帳號成功登入並取得另一組有效的 Session Cookie
    And 該會員已取得尚未使用的有效重設密碼權杖 "reset-revoke-sessions-token"
    When 使用者攜帶驗證權杖 "reset-revoke-sessions-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 200
    And 該會員應有 0 筆有效 Session
    And 該會員共有 2 筆 Session 紀錄且皆已記錄撤銷時間
    And 另一位會員應仍有 1 筆有效 Session

  Scenario Outline: 重設密碼的權杖無法使用時，不撤銷任何 Session
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 該會員已取得<權杖狀態>的重設密碼權杖 "<權杖>"
    When 使用者攜帶驗證權杖 "<權杖>" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410
    And 該會員應有 1 筆有效 Session

    Examples:
      | 權杖狀態 | 權杖                         |
      | 已過期   | reset-keep-sessions-expired  |
      | 已使用   | reset-keep-sessions-used     |

  Scenario: 查無重設密碼權杖時，不撤銷任何 Session
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    When 使用者攜帶驗證權杖 "reset-keep-sessions-unknown" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 404
    And 該會員應有 1 筆有效 Session

  Scenario: 同一個重設權杖第二次使用被拒絕，且不撤銷重設後新登入的 Session
    Given 使用者已於「裝置 A」成功登入並取得有效的 Session Cookie
    And 該會員已取得尚未使用的有效重設密碼權杖 "reset-twice-token"
    And 使用者攜帶驗證權杖 "reset-twice-token" 設定新密碼 "N3wP@ssw0rd2026!" 並確認密碼 "N3wP@ssw0rd2026!" 呼叫重設密碼 API
    And 使用者以新密碼 "N3wP@ssw0rd2026!" 重新登入並取得有效的 Session Cookie
    When 使用者攜帶驗證權杖 "reset-twice-token" 設定新密碼 "An0therP@ss2026!" 並確認密碼 "An0therP@ss2026!" 呼叫重設密碼 API
    Then 回應狀態碼應為 410
    And 該會員應有 1 筆有效 Session
