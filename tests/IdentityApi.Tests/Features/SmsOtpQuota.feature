Feature: 簡訊驗證碼發送額度（防簡訊轟炸）
  身為平台維運
  我希望每支手機與每個來源 IP 的簡訊發送量有上限
  以免被拿來大量發簡訊造成費用與騷擾

  # 設計（#81）：既有 60 秒冷卻之外，每支手機（不分用途）每小時 3 則、每日 10 則；每個來源 IP 每日 20 則（測試調成 3）。
  # 超過一律 429＋Retry-After（距離最早一筆額度釋出的秒數）。

  Scenario: 每支手機每小時最多 3 則，不分用途；滿一小時後額度釋出
    Given 一支全新的手機號碼
    When 該手機依序發送 "PhoneVerification"、"Login"、"PasswordReset" 用途的簡訊，每次間隔 61 秒
    Then 這 3 次簡訊發送都應成功
    When 再過 61 秒該手機發送 "PhoneVerification" 用途的簡訊
    Then 簡訊發送回應狀態碼應為 429
    And Retry-After 應為 3356 秒
    When 簡訊情境時間經過 3357 秒
    And 該手機發送 "PhoneVerification" 用途的簡訊
    Then 簡訊發送回應狀態碼應為 200

  Scenario: 每支手機每日最多 10 則
    Given 一支全新的手機號碼
    When 該手機每小時發送 3 則共 3 個小時，再發送第 10 則
    And 再過 61 秒該手機發送 "Login" 用途的簡訊
    Then 簡訊發送回應狀態碼應為 429
    And Retry-After 應大於 3600 秒

  Scenario: 超額只影響該手機，其他手機照常
    Given 一支全新的手機號碼
    And 該手機已用完每小時額度
    When 另一支全新的手機號碼發送 "PhoneVerification" 用途的簡訊
    Then 簡訊發送回應狀態碼應為 200

  Scenario: 每個來源 IP 每日額度，與手機無關；換 IP 不受影響，隔天釋出
    Given 每個來源 IP 每日額度為 3
    When 同一個來源 IP 對 3 支不同的全新手機各發送一則簡訊
    And 同一個來源 IP 再對另一支全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 429
    And Retry-After 應大於 0 秒
    When 換另一個來源 IP 對全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 200
    When 回到原來的來源 IP 並經過 86401 秒後對全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 200

  Scenario: 已登入會員有每日額度，匿名呼叫不受此限
    Given 每個會員每日簡訊額度為 3，且有一位已登入的會員
    When 這位會員連續對 3 支不同的全新手機各發送一則簡訊
    And 這位會員再對另一支全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 429
    When 匿名使用者對全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 200

  Scenario: 全站每日上限：達上限後一律回 503＋Retry-After，24 小時後恢復
    Given 全站每日簡訊上限為 3，且時間已推進到各情境資料之外
    When 全站對 3 支全新手機各發送一則簡訊
    And 全站再對一支全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 503
    And Retry-After 應大於 0 秒
    When 簡訊情境時間經過 86401 秒
    And 全站再對一支全新手機發送簡訊
    Then 簡訊發送回應狀態碼應為 200
