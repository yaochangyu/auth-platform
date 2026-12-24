Feature: 禁止沿用目前及前 3 次密碼
  身為會員
  我希望不能把密碼改回最近用過的那幾組
  以免外流過的舊密碼再度生效

  # 規格：docs/specs/password-policy.md（#113）。歷史只存雜湊，最多 3 筆。
  # P1～P5 代表五組互不相同且符合強度規則的密碼。每個情境的 Email 不可重複。

  Background:
    Given 初始化測試伺服器

  Scenario: 改密碼不可與目前密碼相同
    Given 會員 "hist-current@example.com" 以密碼 P1 建立並已登入
    When 該會員將密碼由 P1 改為 P1
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    And 該會員的密碼歷史應有 0 筆
    And 該會員的 Security Stamp 應未改變

  Scenario Outline: 前 3 次用過的密碼都被拒
    Given 會員 "hist-<舊密碼>@example.com" 以密碼 P1 建立並已登入
    And 該會員依序將密碼改為 P2、P3、P4
    When 該會員將密碼由 P4 改為 <舊密碼>
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"

    Examples:
      | 舊密碼 |
      | P1     |
      | P2     |
      | P3     |

  Scenario: 第 4 次以前的密碼可再使用，歷史只留 3 筆雜湊
    Given 會員 "hist-oldest@example.com" 以密碼 P1 建立並已登入
    And 該會員依序將密碼改為 P2、P3、P4、P5
    When 該會員將密碼由 P5 改為 P1
    Then 回應狀態碼應為 200
    And 該會員的密碼歷史應有 3 筆
    And 該會員的密碼歷史不應包含任何明文密碼

  Scenario: 目前密碼錯誤時不透露新密碼是否用過
    Given 會員 "hist-oracle@example.com" 以密碼 P1 建立並已登入
    And 該會員依序將密碼改為 P2
    When 該會員以錯誤的目前密碼將密碼改為 P1
    Then 回應狀態碼應為 401

  Scenario: 重設密碼沿用舊密碼被拒，權杖仍可改用新密碼
    Given 會員 "hist-reset@example.com" 以密碼 P1 建立並已登入
    And 該會員依序將密碼改為 P2
    And 該會員取得重設密碼權杖
    When 以該權杖重設密碼為 P1
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"
    When 以該權杖重設密碼為 P3
    Then 回應狀態碼應為 200
    And 該會員的密碼歷史應有 2 筆

  Scenario: 上線前的舊密碼沒有歷史，只比對目前密碼
    Given 一名上線前就存在、目前密碼為 P2 且沒有密碼歷史的會員 "hist-legacy@example.com" 已登入
    When 該會員將密碼由 P2 改為 P1
    Then 回應狀態碼應為 200
    And 該會員的密碼歷史應有 1 筆
    When 該會員將密碼由 P1 改為 P2
    Then 回應狀態碼應為 400
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/password-reused"

  Scenario: 待驗證會員重複註冊不變更密碼、不重新起算
    Given 以 Email "hist-pending@example.com" 與密碼 P1 註冊
    When 以 Email "hist-pending@example.com" 與密碼 P2 註冊
    Then 回應狀態碼應為 201
    And 該會員的密碼雜湊與起算時間應與第一次註冊相同
    And 該會員的密碼歷史應有 0 筆
