Feature: 社群登入會員設定密碼
  身為用社群帳號建立、還沒有密碼的會員
  我希望用 Email 驗證碼設定密碼，並在需要「目前密碼」的敏感操作前被明確提示先設定
  以便我之後能用密碼登入，也能使用變更 Email、手機、二階段驗證等需要密碼的功能

  # 社群登入建立的會員沒有密碼（密碼雜湊為空）。需要「目前密碼」的操作（改密碼、改 Email、改手機、啟用／停用二階段驗證、
  # 產生復原碼、登出所有裝置）遇到沒有密碼的會員，一律回 400（type=password-not-set，「請先設定密碼」），
  # 且不計入退避與累計、不寫入失敗紀錄。
  # 設定密碼：POST /member/password/set-code 寄 6 位數驗證碼（10 分鐘有效、每分鐘 1 封、錯誤 5 次作廢），
  # POST /member/password/set 以驗證碼與新密碼（強度同變更密碼）設定；成功後輪替 Security Stamp、
  # 登出其他裝置、清除信任裝置、撤銷已授權應用程式的 Token（授權紀錄保留，與變更密碼一致），目前這台維持登入。
  # 沒有密碼的會員不可能已啟用二階段驗證（啟用都需要目前密碼），所以不另寫「2FA 會員設定密碼」的情境。
  # 密碼登入停用中的會員仍可寄碼與設定密碼（驗證碼錯誤次數另計）；設定成功即解除停用。
  # 設定之後，所有敏感操作的規則與一般會員完全相同。「忘記密碼」流程對沒有密碼的會員同樣可用。

  Background:
    Given 初始化測試伺服器，並啟用社群登入提供者 "google" 與 "microsoft"

  Scenario: 無密碼會員以 Email 驗證碼設定密碼，之後可用密碼登入
    Given 假提供者的使用者為 sub "g-6001"、email "setpw@example.com"、email 已驗證、name "設密碼會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 204
    And 應寄出一封設定密碼驗證碼信到 "setpw@example.com"
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204
    And 該會員應已設定密碼
    When 使用者以 Email "setpw@example.com" 密碼 "N3wP@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 設定密碼後輪替 Security Stamp、登出其他裝置、清除信任裝置與已授權應用程式，目前這台維持登入
    Given 假提供者的使用者為 sub "g-6002"、email "setpw-revoke@example.com"、email 已驗證、name "多裝置會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以另一個瀏覽器以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "乙"
    And 該會員有一個信任裝置
    And 該會員已授權第三方應用程式，產生 2 筆有效的 OAuth token 與 0 筆有效的 OAuth authorization
    And 記下該會員目前的 Security Stamp
    When 以 Session "甲" 寄送設定密碼驗證碼
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204
    And 回應應發行 Session Cookie
    And 該會員的 Security Stamp 應已改變
    And 以 Session "甲" 查詢會員資料應回 200
    And 以 Session "乙" 查詢會員資料應回 401
    And 該會員應有 1 筆有效 Session
    And 該會員應沒有任何信任裝置
    And 該會員應有 2 筆已撤銷的 OAuth token 與 0 筆已撤銷的 OAuth authorization

  Scenario: 已經設定過密碼的會員，再寄驗證碼或再設定都回 409
    Given 假提供者的使用者為 sub "g-6003"、email "setpw-twice@example.com"、email 已驗證、name "設兩次的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 409
    When 以 Session "甲" 以驗證碼 "123456" 與新密碼 "An0ther!Passw0rd" 設定密碼
    Then 回應狀態碼應為 409
    And 該會員的密碼應仍可用 "N3wP@ssw0rd2026!" 登入

  Scenario: Email 尚未驗證的無密碼會員不能寄送設定密碼驗證碼
    Given 假提供者的使用者為 sub "m-6001"、email "setpw-unverified@example.com"、email 已驗證、name "微軟會員"
    And 瀏覽器已以 "microsoft" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 400
    And 回應的錯誤類型應為 "https://auth.1111.com.tw/errors/email-not-verified"
    And 不應寄出任何設定密碼驗證碼信到 "setpw-unverified@example.com"
    When 以 Session "甲" 以驗證碼 "123456" 與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼

  Scenario: 未登入不能寄送或設定
    When 沒有登入的使用者寄送設定密碼驗證碼
    Then 回應狀態碼應為 401
    When 沒有登入的使用者以驗證碼 "123456" 與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 401

  Scenario: 一分鐘內重複寄送回 429 並帶 Retry-After，滿一分鐘後可重寄，舊碼失效
    Given 假提供者的使用者為 sub "g-6004"、email "setpw-resend@example.com"、email 已驗證、name "狂按重寄的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    And 記下最近寄到 "setpw-resend@example.com" 的設定密碼驗證碼為舊碼
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 429
    And 回應的 Retry-After 應大於 0 秒
    When 時間經過 58 秒
    And 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 429
    When 時間經過 3 秒
    And 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 204
    When 以 Session "甲" 以舊碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

  Scenario: 驗證碼 10 分鐘後過期
    Given 假提供者的使用者為 sub "g-6005"、email "setpw-expired@example.com"、email 已驗證、name "太慢的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 時間經過 11 分鐘
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼

  Scenario: 驗證碼錯誤回 400，不設定密碼；錯 4 次後輸入正確的碼仍可完成
    Given 假提供者的使用者為 sub "g-6006"、email "setpw-wrong@example.com"、email 已驗證、name "手滑的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 以 Session "甲" 以驗證碼 "000000" 與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼
    When 以 Session "甲" 連續 3 次以錯誤的驗證碼設定密碼
    Then 該會員的失敗登入次數應為 0
    And 該會員應沒有任何登入失敗紀錄
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

  Scenario: 驗證碼連續錯誤 5 次即作廢，之後連正確的碼也不能用；重新寄送後新碼可用
    Given 假提供者的使用者為 sub "g-6007"、email "setpw-guess@example.com"、email 已驗證、name "亂猜的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 以 Session "甲" 連續 5 次以錯誤的驗證碼設定密碼
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼
    When 時間經過 61 秒
    And 以 Session "甲" 寄送設定密碼驗證碼
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

  Scenario Outline: 新密碼不符合規則回 400，且驗證碼不被消耗
    Given 假提供者的使用者為 sub "<sub>"、email "<email>"、email 已驗證、name "弱密碼的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼、新密碼 "<newPassword>" 與確認密碼 "<confirm>" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

    Examples:
      | sub     | email                  | newPassword      | confirm           |
      | g-6008a | setpw-weak-a@example.com | short            | short             |
      | g-6008b | setpw-weak-b@example.com | alllowercase1234 | alllowercase1234  |
      | g-6008c | setpw-weak-c@example.com | N3wP@ssw0rd2026! | N3wP@ssw0rd2026?  |

  Scenario Outline: 沒有密碼的會員做需要目前密碼的敏感操作，回 400 提示先設定密碼，且不累計失敗、不觸發退避
    Given 假提供者的使用者為 sub "<sub>"、email "<email>"、email 已驗證、name "還沒設密碼的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 呼叫 <method> <path>，內容為 <body>
    Then 回應狀態碼應為 400
    And 回應的錯誤類型應為 "https://auth.1111.com.tw/errors/password-not-set"
    And 該會員的失敗登入次數應為 0
    And 該會員應沒有任何登入失敗紀錄
    And 該會員應沒有設定密碼

    Examples:
      | sub     | email                       | method | path                                          | body |
      | g-6009a | setpw-sens-a@example.com    | PUT    | /api/v1/member/password                       | {"currentPassword":"P@ssw0rd2026!","newPassword":"N3wP@ssw0rd2026!","confirmPassword":"N3wP@ssw0rd2026!"} |
      | g-6009b | setpw-sens-b@example.com    | POST   | /api/v1/member/email-change                   | {"newEmail":"another-address@example.com","currentPassword":"P@ssw0rd2026!"} |
      | g-6009c | setpw-sens-c@example.com    | PUT    | /api/v1/member/phone                          | {"phoneNumber":"0912345678","code":"123456","currentPassword":"P@ssw0rd2026!"} |
      | g-6009d | setpw-sens-d@example.com    | POST   | /api/v1/member/two-factor/totp/setup          | {"currentPassword":"P@ssw0rd2026!"} |
      | g-6009e | setpw-sens-e@example.com    | POST   | /api/v1/member/two-factor/email-otp/send      | {"currentPassword":"P@ssw0rd2026!","purpose":"enable"} |
      | g-6009f | setpw-sens-f@example.com    | POST   | /api/v1/member/two-factor/recovery-codes      | {"currentPassword":"P@ssw0rd2026!","code":"123456"} |
      | g-6009g | setpw-sens-g@example.com    | POST   | /api/v1/member/two-factor/disable             | {"currentPassword":"P@ssw0rd2026!","code":"123456"} |
      | g-6009h | setpw-sens-h@example.com    | POST   | /api/v1/member/two-factor/email-otp/disable   | {"currentPassword":"P@ssw0rd2026!","code":"123456"} |
      | g-6009i | setpw-sens-i@example.com    | POST   | /api/v1/member/sessions/logout-all            | {"currentPassword":"P@ssw0rd2026!"} |

  Scenario: 設定密碼之後，敏感操作與一般會員完全相同：密碼錯誤累計失敗，密碼正確則通過
    Given 假提供者的使用者為 sub "g-6010"、email "setpw-after@example.com"、email 已驗證、name "設完密碼的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已設定密碼為 "N3wP@ssw0rd2026!"
    When 以 Session "甲" 呼叫 POST /api/v1/member/sessions/logout-all，內容為 {"currentPassword":"wrong-Passw0rd!"}
    Then 回應狀態碼應為 401
    And 該會員的失敗登入次數應為 1
    When 以 Session "甲" 呼叫 POST /api/v1/member/sessions/logout-all，內容為 {"currentPassword":"N3wP@ssw0rd2026!"}
    Then 回應狀態碼應為 200

  Scenario: 「忘記密碼」流程對沒有密碼的會員同樣可設定密碼
    Given 假提供者的使用者為 sub "g-6011"、email "setpw-forgot@example.com"、email 已驗證、name "忘記密碼的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    When 使用者以 Email "setpw-forgot@example.com" 申請重設密碼
    Then 回應狀態碼應為 200
    When 使用者以最近寄到的重設密碼連結與新密碼 "N3wP@ssw0rd2026!" 重設密碼
    Then 回應狀態碼應為 200
    And 該會員應已設定密碼
    When 使用者以 Email "setpw-forgot@example.com" 密碼 "N3wP@ssw0rd2026!" 呼叫登入 API
    Then 回應狀態碼應為 200

  Scenario: 驗證碼 9 分鐘內仍有效
    Given 假提供者的使用者為 sub "g-6012"、email "setpw-9min@example.com"、email 已驗證、name "九分鐘的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 時間經過 9 分鐘
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

  Scenario: 驗證碼只存雜湊，資料庫找不到明碼
    Given 假提供者的使用者為 sub "g-6013"、email "setpw-hash@example.com"、email 已驗證、name "雜湊的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 資料庫不應保存設定密碼驗證碼的明碼

  Scenario: A 會員收到的驗證碼不能讓 B 會員設定密碼，A 自己仍可用
    Given 假提供者的使用者為 sub "g-6014"、email "setpw-a@example.com"、email 已驗證、name "甲會員"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    And 假提供者的使用者為 sub "g-6015"、email "setpw-b@example.com"、email 已驗證、name "乙會員"
    And 以另一個瀏覽器以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "乙"
    And 以 Session "乙" 已寄送設定密碼驗證碼
    When 以 Session "乙" 以寄到 "setpw-a@example.com" 的最近設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And Email 為 "setpw-b@example.com" 的會員應沒有設定密碼
    When 以 Session "甲" 以寄到 "setpw-a@example.com" 的最近設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204

  Scenario: 重設密碼流程用的權杖不能當設定密碼驗證碼
    Given 假提供者的使用者為 sub "g-6016"、email "setpw-token@example.com"、email 已驗證、name "權杖的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    When 使用者以 Email "setpw-token@example.com" 申請重設密碼
    And 以 Session "甲" 以驗證碼 "123456" 與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼

  Scenario: 密碼登入停用中的無密碼會員仍可寄碼與設定密碼，設定後解除停用
    Given 假提供者的使用者為 sub "g-6017"、email "setpw-locked@example.com"、email 已驗證、name "停用的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 該會員的密碼登入已停用
    When 以 Session "甲" 寄送設定密碼驗證碼
    Then 回應狀態碼應為 204
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 204
    And 以 Email "setpw-locked@example.com" 與密碼 "N3wP@ssw0rd2026!" 登入應回應 200

  Scenario: 同一個驗證碼同時送出兩次設定，只有一次成功，最後能用成功那一次的密碼登入
    Given 假提供者的使用者為 sub "g-6018"、email "setpw-parallel@example.com"、email 已驗證、name "並行的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 以 Session "甲" 以最近寄到的設定密碼驗證碼同時送出 2 次設定密碼，新密碼各不相同
    Then 其中恰有 1 次回應 204，其餘回應 400 或 409
    And 該會員的密碼應為回應 204 的那一個

  Scenario: 並行送出 10 個錯誤驗證碼，錯誤次數不會遺失，之後正確的碼也不能用
    Given 假提供者的使用者為 sub "g-6019"、email "setpw-flood@example.com"、email 已驗證、name "狂猜的人"
    And 瀏覽器已以 "google" 社群登入並在提供者端同意
    And 記下目前的社群 Session 為 "甲"
    And 以 Session "甲" 已寄送設定密碼驗證碼
    When 以 Session "甲" 同時送出 10 次錯誤的驗證碼設定密碼
    And 以 Session "甲" 以最近寄到的設定密碼驗證碼與新密碼 "N3wP@ssw0rd2026!" 設定密碼
    Then 回應狀態碼應為 400
    And 該會員應沒有設定密碼
