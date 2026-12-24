@first-admin-setup
Feature: Token 撤銷與會員變更同一交易
  身為發現帳號可能被盜用的會員
  我希望撤銷第三方 Token 失敗時整個操作不生效
  以便我不會誤以為已經安全，而第三方仍能存取我的帳號

  # 工單 #130。故障注入：以資料庫 trigger 讓 openiddict_* 的更新丟例外，故每個情境使用獨立資料庫。
  # 「會員狀態」＝密碼雜湊、安全戳記、密碼起算時間、密碼歷史、Session、信任裝置、
  # 權杖與驗證碼是否已使用、Outbox 信件、稽核筆數、第三方 Token 與授權的狀態。

  Background:
    Given 全新資料庫上啟動的測試伺服器
    And 撤銷情境的會員 "revoke-tx@example.com"

  Scenario Outline: 撤銷失敗時整筆回復，排除故障後以同一憑據重送即成功
    Given 該會員已準備好 "<異動>"，且有多個 Session、信任裝置、待確認的 Email 變更與第三方授權
    And 撤銷第三方<撤銷對象>時資料庫會失敗
    When 該會員送出撤銷情境的異動
    Then 回應狀態碼應為 500
    And 撤銷情境的會員狀態應完全未改變
    When 撤銷故障排除後該會員重送同一異動
    Then 撤銷情境的回應應為成功
    And 該會員的第三方 Token 應全部已撤銷

    Examples:
      | 異動         | 撤銷對象 |
      | 登出所有裝置 | Token    |
      | 登出所有裝置 | 授權     |
      | 改密碼       | Token    |
      | 重設密碼     | Token    |
      | 首次設定密碼 | Token    |
      | 到期強制變更 | Token    |

  # 撤銷本身成功、提交才失敗：Token 若走另一條連線，會留下「已撤銷」而會員資料已回復。
  Scenario Outline: 撤銷後提交失敗時，Token 與會員資料一起回復
    Given 該會員已準備好 "<異動>"，且有多個 Session、信任裝置、待確認的 Email 變更與第三方授權
    And 撤銷完成後提交時資料庫會失敗
    When 該會員送出撤銷情境的異動
    Then 回應狀態碼應為 500
    And 撤銷情境的會員狀態應完全未改變

    Examples:
      | 異動         |
      | 登出所有裝置 |
      | 改密碼       |
      | 首次設定密碼 |

  # 登出所有裝置的成功行為見 LogoutAllDevices.feature。改密碼類只撤銷 Token，保留授權（同意紀錄）。
  Scenario Outline: 成功時撤銷第三方 Token 並保留授權
    Given 該會員已準備好 "<異動>"，且有多個 Session、信任裝置、待確認的 Email 變更與第三方授權
    When 該會員送出撤銷情境的異動
    Then 撤銷情境的回應應為成功
    And 該會員的第三方 Token 應全部已撤銷
    And 該會員的第三方授權應仍有效

    Examples:
      | 異動         |
      | 改密碼       |
      | 重設密碼     |
      | 首次設定密碼 |
      | 到期強制變更 |

  # 解除共用後，同一請求後續仍要能使用授權伺服器的資料庫。
  Scenario Outline: 撤銷交易結束後，同一範圍的授權伺服器資料庫仍可使用
    When 在同一範圍內撤銷該會員的 Token 後<結束方式>交易
    Then 該範圍的授權伺服器資料庫仍可查詢

    Examples:
      | 結束方式 |
      | 提交     |
      | 回復     |
