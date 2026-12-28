Feature: 主機時鐘回撥時的登入失敗退避
  身為會員
  我希望伺服器校時或主機時鐘落差不會讓我被誤擋或多等
  同時也不會因此讓猜密碼的人提早重試

  # 規格：docs/specs/login-backoff.md「時鐘回撥」（#208）。
  # 「已連續失敗 N 次」指實際送出 N 次錯誤嘗試，每次之間推進到可再試，最後一次之後不推進時鐘。
  # 第二步與重新輸入密碼的正確憑證用復原碼或密碼，避免回撥後 TOTP 時間區間倒退。

  Background:
    Given 初始化測試伺服器
    And 系統有一名狀態為 "Active" 的會員 "rollback@example.com"，密碼為 "P@ssw0rd2026!"

  # ---------- 密碼登入 ----------

  Scenario Outline: 不需等待的失敗後時鐘回撥，正確密碼照常登入
    Given "rollback@example.com" 已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200
    And 回應不應要求等待

    Examples:
      | 次數 |
      | 1    |
      | 2    |
      | 3    |

  Scenario Outline: 不需等待的失敗後時鐘回撥，錯誤密碼回一般失敗而非 429
    Given "rollback@example.com" 已連續失敗 <次數> 次
    When 主機時鐘回撥 <回撥> 秒
    And 以 Email "rollback@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
    And 回應應要求等待 <秒> 秒

    Examples:
      | 次數 | 回撥 | 秒 |
      | 1    | 2    | 0  |
      | 2    | 2    | 0  |
      | 3    | 2    | 5  |
      | 3    | 3600 | 5  |

  Scenario Outline: 需要等待時回撥，剩餘秒數不超過規定長度，期滿前不放行
    Given "rollback@example.com" 已連續失敗 <次數> 次
    When 主機時鐘回撥 <回撥> 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應應要求等待 <秒> 秒
    And 會員 "rollback@example.com" 的失敗次數應為 <次數>
    When 時間經過 <前一秒> 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 1 秒
    When 時間經過 1 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200

    Examples:
      | 次數 | 回撥 | 秒  | 前一秒 |
      | 4    | 2    | 5   | 4      |
      | 5    | 2    | 30  | 29     |
      | 6    | 2    | 300 | 299    |
      | 4    | 3600 | 5   | 4      |
      | 5    | 3600 | 30  | 29     |
      | 6    | 3600 | 300 | 299    |

  # 4 次失敗後先經過 3 秒再回撥：剩餘＝2＋回撥幅度。超過 5 秒才重定放行時間。
  Scenario Outline: 回撥後剩餘未超過規定長度時，放行時間不變
    Given "rollback@example.com" 已連續失敗 4 次
    When 時間經過 3 秒
    And 主機時鐘回撥 <回撥> 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 <剩餘> 秒
    When 時間經過 <前一秒> 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 1 秒
    When 時間經過 1 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200

    # 回撥 3 秒：剩餘剛好等於規定長度；回撥 4 秒：超過 1 秒，壓回 5 秒。
    Examples:
      | 回撥 | 剩餘 | 前一秒 |
      | 2    | 4    | 3      |
      | 3    | 5    | 4      |
      | 4    | 5    | 4      |

  Scenario: 重定放行時間後照常倒數，再次回撥也不超過規定長度
    Given "rollback@example.com" 已連續失敗 5 次
    When 主機時鐘回撥 100 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應應要求等待 30 秒
    When 時間經過 10 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 20 秒
    When 主機時鐘回撥 100 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 30 秒
    When 時間經過 30 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 200

  # ---------- 24 小時重新起算 ----------

  # 第 5 次失敗後經過 <秒> 秒再回撥 2 秒：照主機時鐘距最後一次失敗為 <秒>－2 秒。
  Scenario Outline: 小幅回撥不會讓退避提早重新起算
    Given "rollback@example.com" 已連續失敗 5 次
    When 時間經過 <秒> 秒
    And 主機時鐘回撥 2 秒
    And 以 Email "rollback@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入
    Then 回應狀態碼應為 401
    And 回應應要求等待 <等待> 秒

    Examples:
      | 秒    | 等待 |
      | 86400 | 300  |
      | 86401 | 300  |
      | 86402 | 0    |

  # ---------- 停用 ----------

  Scenario Outline: 時鐘回撥不影響密碼登入停用
    Given "rollback@example.com" 帳號累計已連續失敗 99 次
    And 以 Email "rollback@example.com" 與密碼 "Wrong-P@ssw0rd!" 登入應回應 403
    When 主機時鐘回撥 <回撥> 秒
    And 以 Email "rollback@example.com" 與密碼 "P@ssw0rd2026!" 登入
    Then 回應狀態碼應為 403
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-login-disabled"

    Examples:
      | 回撥 |
      | 2    |
      | 3600 |

  # ---------- 登入第二步 ----------

  Scenario Outline: 第二步不需等待的失敗後時鐘回撥，照常比對第二因子
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 已啟用 Authenticator
    And 會員 "rollback@example.com" 第二因子已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 會員 "rollback@example.com" 以票證與驗證碼 "000000" 完成登入
    Then 回應狀態碼應為 400
    And 回應應要求等待 <秒> 秒

    Examples:
      | 次數 | 秒 |
      | 1    | 0  |
      | 2    | 0  |
      | 3    | 5  |

  Scenario Outline: 第二步不需等待的失敗後時鐘回撥，正確的復原碼可登入
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 已啟用 Authenticator
    And 會員 "rollback@example.com" 第二因子已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 會員 "rollback@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 200

    Examples:
      | 次數 |
      | 1    |
      | 2    |
      | 3    |

  Scenario Outline: 第二步需要等待時回撥，剩餘秒數不超過規定長度，期滿前不放行
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 已啟用 Authenticator
    And 會員 "rollback@example.com" 第二因子已連續失敗 <次數> 次
    When 主機時鐘回撥 <回撥> 秒
    And 會員 "rollback@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應應要求等待 <秒> 秒
    And 會員 "rollback@example.com" 的失敗次數應為 <次數>
    When 時間經過 <前一秒> 秒
    And 會員 "rollback@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 429
    And 回應應要求等待 1 秒
    When 時間經過 1 秒
    And 會員 "rollback@example.com" 以票證與第 1 組復原碼完成登入
    Then 回應狀態碼應為 200

    Examples:
      | 次數 | 回撥 | 秒  | 前一秒 |
      | 4    | 2    | 5   | 4      |
      | 5    | 2    | 30  | 29     |
      | 6    | 2    | 300 | 299    |
      | 4    | 3600 | 5   | 4      |

  # ---------- 寄送第二步驗證碼 ----------
  # 先經過 3600 秒，讓回撥不會撞到綁定時那封信的每分鐘 1 封限制（該限制不在 #208 範圍）。

  Scenario Outline: 不需等待的失敗後時鐘回撥，照常寄出第二步驗證碼
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 的第二因子設定為 "兩者皆有"
    And 時間經過 3600 秒
    And 會員 "rollback@example.com" 第二因子已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 會員 "rollback@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 204

    Examples:
      | 次數 |
      | 1    |
      | 2    |
      | 3    |

  Scenario Outline: 寄送第二步驗證碼需要等待時回撥，剩餘秒數不超過規定長度，期滿前不寄
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 的第二因子設定為 "兩者皆有"
    And 時間經過 3600 秒
    And 會員 "rollback@example.com" 第二因子已連續失敗 <次數> 次
    When 主機時鐘回撥 <回撥> 秒
    And 會員 "rollback@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應應要求等待 <秒> 秒
    When 時間經過 <前一秒> 秒
    And 會員 "rollback@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 429
    And 回應應要求等待 1 秒
    When 時間經過 1 秒
    And 會員 "rollback@example.com" 要求寄出登入用的 Email 驗證碼
    Then 回應狀態碼應為 204

    Examples:
      | 次數 | 回撥 | 秒  | 前一秒 |
      | 4    | 2    | 5   | 4      |
      | 5    | 2    | 30  | 29     |
      | 6    | 2    | 300 | 299    |
      | 4    | 600  | 5   | 4      |

  # ---------- 敏感操作重新輸入密碼 ----------

  Scenario Outline: 重新輸入密碼不需等待的失敗後時鐘回撥，正確密碼可操作
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 重新輸入密碼已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 會員 "rollback@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200

    Examples:
      | 次數 |
      | 1    |
      | 2    |
      | 3    |

  Scenario Outline: 重新輸入密碼不需等待的失敗後時鐘回撥，錯誤密碼回 401 而非 429
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 重新輸入密碼已連續失敗 <次數> 次
    When 主機時鐘回撥 2 秒
    And 會員 "rollback@example.com" 以錯誤密碼呼叫 "登出所有裝置" 1 次
    Then 回應狀態碼應為 401
    And 回應應要求等待 <秒> 秒

    Examples:
      | 次數 | 秒 |
      | 1    | 0  |
      | 2    | 0  |
      | 3    | 5  |

  Scenario Outline: 重新輸入密碼需要等待時回撥，剩餘秒數不超過規定長度，期滿前不放行
    Given 會員 "rollback@example.com" 已以密碼 "P@ssw0rd2026!" 登入並持有 Session Cookie
    And 會員 "rollback@example.com" 重新輸入密碼已連續失敗 <次數> 次
    When 主機時鐘回撥 <回撥> 秒
    And 會員 "rollback@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 429
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/login-backoff"
    And 回應應要求等待 <秒> 秒
    And 會員 "rollback@example.com" 的失敗次數應為 <次數>
    When 時間經過 <前一秒> 秒
    And 會員 "rollback@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 429
    And 回應應要求等待 1 秒
    When 時間經過 1 秒
    And 會員 "rollback@example.com" 以正確密碼呼叫 "登出所有裝置"
    Then 回應狀態碼應為 200

    Examples:
      | 次數 | 回撥 | 秒  | 前一秒 |
      | 4    | 2    | 5   | 4      |
      | 5    | 2    | 30  | 29     |
      | 6    | 2    | 300 | 299    |
      | 4    | 3600 | 5   | 4      |
