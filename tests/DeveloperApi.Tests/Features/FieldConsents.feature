Feature: 開發者逐欄申請會員資料欄位與上線後變更規則
  身為開發者
  我希望在建立或編輯應用程式時逐欄申請所需的會員資料欄位、必要/選填與使用目的
  並在應用程式上線後，縮減欄位立即生效，擴張或實質變更送交管理員重審而不中斷既有授權

  Background:
    Given 初始化 Developer API 測試伺服器

  Scenario: 建立申請單時逐欄申請會員資料欄位
    When 開發者 "Alice" 送出含欄位授權的申請單，名稱 "欄位測試應用"，欄位為：
      | field    | required | purpose            |
      | nickname | true     | 顯示您的公開暱稱   |
      | email    | false    | 寄送通知與帳單摘要 |
    Then 回應狀態碼應為 201
    And 回應的欄位變更狀態應為 "None"
    And 回應的生效中欄位應有 0 筆
    And 回應的待審欄位應包含：
      | field    | required | purpose            |
      | nickname | true     | 顯示您的公開暱稱   |
      | email    | false    | 寄送通知與帳單摘要 |

  Scenario Outline: 欄位申請格式或內容不合法時拒絕建立
    When 開發者 "Alice" 送出含單一欄位授權的申請單，名稱 "不合法欄位應用"，欄位 "<field>"、必要 "<required>"、目的 "<purpose>"
    Then 回應狀態碼應為 400

    Examples:
      | field        | required | purpose        |
      | status       | true     | 內部狀態       |
      | unknown_col  | false    | 未知欄位       |
      | nickname     | true     |                |

  Scenario: 申請重複的會員資料欄位時拒絕建立
    When 開發者 "Alice" 送出含欄位授權的申請單，名稱 "重複欄位應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 用途一   |
      | nickname | false    | 用途二   |
    Then 回應狀態碼應為 400

  Scenario: 被退件的專案重新送審時可更新申請欄位設定
    Given 開發者 "Alice" 已建立含欄位授權的專案 "退件重送應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "退件重送應用" 已被管理員退件，原因 "請補充目的"
    When 開發者 "Alice" 重新送審專案 "退件重送應用" 並更新欄位為：
      | field        | required | purpose          |
      | nickname     | false    | 顯示您的個人暱稱 |
      | phone_number | false    | 簡訊通知物流狀態 |
    Then 回應狀態碼應為 200
    And 回應的專案狀態應為 "PendingReview"
    And 回應的待審欄位應包含：
      | field        | required | purpose          |
      | nickname     | false    | 顯示您的個人暱稱 |
      | phone_number | false    | 簡訊通知物流狀態 |

  Scenario: 已上線專案移除欄位與必要改選填立即生效且不需重審
    Given 開發者 "Alice" 已建立含欄位授權的專案 "縮減測試應用"，欄位為：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | email    | false    | 寄送電子報   |
    And 專案 "縮減測試應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "縮減測試應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "None"
    And 回應的待審欄位應有 0 筆
    And 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |

  Scenario: 已上線專案新增欄位時進入待審變更且原生效設定維持不變
    Given 開發者 "Alice" 已建立含欄位授權的專案 "新增欄位應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "新增欄位應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "新增欄位應用" 的欄位設定為：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | birthday | false    | 提供生日優惠 |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "PendingReview"
    And 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 回應的待審欄位應包含：
      | field    | required | purpose      |
      | nickname | true     | 顯示暱稱     |
      | birthday | false    | 提供生日優惠 |

  Scenario: 已上線專案將選填改為必要時進入待審變更且原生效設定維持不變
    Given 開發者 "Alice" 已建立含欄位授權的專案 "升格必要應用"，欄位為：
      | field | required | purpose    |
      | email | false    | 寄送通知信 |
    And 專案 "升格必要應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "升格必要應用" 的欄位設定為：
      | field | required | purpose    |
      | email | true     | 寄送通知信 |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "PendingReview"
    And 回應的生效中欄位應包含：
      | field | required | purpose    |
      | email | false    | 寄送通知信 |
    And 回應的待審欄位應包含：
      | field | required | purpose    |
      | email | true     | 寄送通知信 |

  Scenario: 已上線專案變更欄位使用目的時進入待審變更且原生效設定維持不變
    Given 開發者 "Alice" 已建立含欄位授權的專案 "改目的應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "改目的應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "改目的應用" 的欄位設定為：
      | field    | required | purpose          |
      | nickname | true     | 用於排行榜顯示名 |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "PendingReview"
    And 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 回應的待審欄位應包含：
      | field    | required | purpose          |
      | nickname | true     | 用於排行榜顯示名 |

  Scenario: 待審核中的專案不可呼叫上線後欄位變更端點
    Given 開發者 "Alice" 已建立專案 "待審應用"
    When 開發者 "Alice" 更新已上線專案 "待審應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |
    Then 回應狀態碼應為 409

  Scenario: 開發者無法修改他人專案的欄位授權設定
    Given 開發者 "Alice" 已建立含欄位授權的專案 "Alice-欄位專案"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "Alice-欄位專案" 的欄位申請已核准上線
    When 開發者 "Bob" 更新已上線專案 "Alice-欄位專案" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 越權修改 |
    Then 回應狀態碼應為 404
    And 回應應為 Problem Details
    When 開發者 "Alice" 檢視專案 "Alice-欄位專案"
    Then 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
