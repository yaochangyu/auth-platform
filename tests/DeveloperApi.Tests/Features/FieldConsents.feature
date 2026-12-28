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
    And 回應應為 Problem Details

    Examples:
      | field       | required | purpose  |
      | status      | true     | 內部狀態 |
      | unknown_col | false    | 未知欄位 |
      | nickname    | true     |          |

  Scenario: 純空白或超過 200 字的使用目的時拒絕建立
    When 開發者 "Alice" 送出含單一欄位授權的申請單，名稱 "空白目的應用"，欄位 "nickname"、必要 "true"、目的 "   "
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details
    When 開發者 "Alice" 送出含超長目的（201 字）的申請單，名稱 "超長目的應用"，欄位 "nickname"
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details

  Scenario: 欄位授權清單包含 null 元素時拒絕建立並回傳 400
    When 開發者 "Alice" 送出含 null 元素的欄位授權申請單
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details

  Scenario: 申請重複的會員資料欄位時拒絕建立
    When 開發者 "Alice" 送出含欄位授權的申請單，名稱 "重複欄位應用"，欄位為：
      | field    | required | purpose |
      | nickname | true     | 用途一  |
      | nickname | false    | 用途二  |
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details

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
      | field    | required | purpose    |
      | nickname | true     | 顯示暱稱   |
      | email    | false    | 寄送電子報 |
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

  Scenario: 已上線專案移除全部欄位立即生效且不需重審
    Given 開發者 "Alice" 已建立含欄位授權的專案 "全移除應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "全移除應用" 的欄位申請已核准上線
    When 開發者 "Alice" 清空已上線專案 "全移除應用" 的全部欄位設定
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "None"
    And 回應的生效中欄位應有 0 筆
    And 回應的待審欄位應有 0 筆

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

  Scenario: 已上線專案同時縮減與擴張的混合變更，縮減立即生效且擴張送審，涵蓋送出後、退件後與核准後
    Given 開發者 "Alice" 已建立含欄位授權的專案 "混合變更應用"，欄位為：
      | field     | required | purpose    |
      | nickname  | true     | 顯示暱稱   |
      | email     | false    | 寄送通知信 |
      | education | false    | 學歷媒合   |
      | job_title | true     | 職稱顯示   |
    And 專案 "混合變更應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "混合變更應用" 的欄位設定為：
      | field     | required | purpose            |
      | nickname  | false    | 顯示暱稱           |
      | email     | true     | 寄送通知信         |
      | education | false    | 用於進階職缺媒合   |
      | birthday  | false    | 提供生日優惠       |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "PendingReview"
    And 回應的生效中欄位應包含：
      | field     | required | purpose    |
      | nickname  | false    | 顯示暱稱   |
      | email     | false    | 寄送通知信 |
      | education | false    | 學歷媒合   |
    And 回應的待審欄位應包含：
      | field     | required | purpose            |
      | nickname  | false    | 顯示暱稱           |
      | email     | true     | 寄送通知信         |
      | education | false    | 用於進階職缺媒合   |
      | birthday  | false    | 提供生日優惠       |
    When 管理員退件專案 "混合變更應用" 的欄位變更，原因 "需補充說明"
    And 開發者 "Alice" 檢視專案 "混合變更應用"
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "Rejected"
    And 回應的生效中欄位應包含：
      | field     | required | purpose    |
      | nickname  | false    | 顯示暱稱   |
      | email     | false    | 寄送通知信 |
      | education | false    | 學歷媒合   |
    And 回應的待審欄位應包含：
      | field     | required | purpose            |
      | nickname  | false    | 顯示暱稱           |
      | email     | true     | 寄送通知信         |
      | education | false    | 用於進階職缺媒合   |
      | birthday  | false    | 提供生日優惠       |
    When 開發者 "Alice" 更新已上線專案 "混合變更應用" 的欄位設定為：
      | field     | required | purpose            |
      | nickname  | false    | 顯示暱稱           |
      | email     | true     | 寄送通知信         |
      | education | false    | 用於進階職缺媒合   |
      | birthday  | false    | 提供生日優惠       |
    And 管理員核准專案 "混合變更應用" 的欄位變更
    And 開發者 "Alice" 檢視專案 "混合變更應用"
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "None"
    And 回應的待審欄位應有 0 筆
    And 回應的生效中欄位應包含：
      | field     | required | purpose            |
      | nickname  | false    | 顯示暱稱           |
      | email     | true     | 寄送通知信         |
      | education | false    | 用於進階職缺媒合   |
      | birthday  | false    | 提供生日優惠       |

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

  Scenario: 欄位變更被退件後修正重送回到待審核並清除舊退件原因
    Given 開發者 "Alice" 已建立含欄位授權的專案 "退件重送欄位應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "退件重送欄位應用" 的欄位申請已核准上線
    And 專案 "退件重送欄位應用" 的欄位變更已被退件，原因 "目的說明不足"
    When 開發者 "Alice" 更新已上線專案 "退件重送欄位應用" 的欄位設定為：
      | field        | required | purpose          |
      | nickname     | true     | 顯示暱稱         |
      | phone_number | false    | 交易安全簡訊驗證 |
    Then 回應狀態碼應為 200
    And 回應的欄位變更狀態應為 "PendingReview"
    And 回應的欄位變更退件原因應為 null
    And 回應的待審欄位應包含：
      | field        | required | purpose          |
      | nickname     | true     | 顯示暱稱         |
      | phone_number | false    | 交易安全簡訊驗證 |

  Scenario: 更新已上線專案欄位設定驗證失敗時回傳 400 且原生效設定不變
    Given 開發者 "Alice" 已建立含欄位授權的專案 "更新驗證應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    And 專案 "更新驗證應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "更新驗證應用" 的欄位設定為：
      | field  | required | purpose  |
      | status | true     | 內部狀態 |
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details
    When 開發者 "Alice" 更新已上線專案 "更新驗證應用" 的欄位設定為：
      | field    | required | purpose |
      | nickname | true     |         |
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details
    When 開發者 "Alice" 更新已上線專案 "更新驗證應用" 的欄位設定為：
      | field    | required | purpose |
      | nickname | true     | 用途一  |
      | nickname | false    | 用途二  |
    Then 回應狀態碼應為 400
    And 回應應為 Problem Details
    When 開發者 "Alice" 檢視專案 "更新驗證應用"
    Then 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |

  Scenario Outline: 非 Active 狀態的專案不可呼叫上線後欄位變更端點
    Given 開發者 "Alice" 已建立專案 "非啟用應用"
    And 專案 "非啟用應用" 的狀態為 "<狀態>"
    When 開發者 "Alice" 更新已上線專案 "非啟用應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |
    Then 回應狀態碼應為 409
    And 回應的 Problem Details 應包含訊息 "只有啟用中的應用程式可變更會員資料欄位設定。"

    Examples:
      | 狀態          |
      | PendingReview |
      | Rejected      |
      | Suspended     |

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
    And 回應的欄位變更狀態應為 "None"
    And 回應的待審欄位應有 0 筆

  Scenario: 已上線專案純縮減或混合變更後，保留的生效中欄位 added_at 仍維持原值
    Given 開發者 "Alice" 已建立含欄位授權的專案 "保留時間應用"，欄位為：
      | field     | required | purpose    |
      | nickname  | true     | 顯示暱稱   |
      | email     | false    | 寄送通知信 |
      | education | false    | 學歷媒合   |
    And 專案 "保留時間應用" 的欄位申請已核准上線且已記錄既有 added_at
    When 開發者 "Alice" 更新已上線專案 "保留時間應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |
    Then 回應狀態碼應為 200
    And 專案 "保留時間應用" 生效中欄位 "nickname" 的 added_at 應維持原值
    When 開發者 "Alice" 更新已上線專案 "保留時間應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | false    | 顯示暱稱 |
      | birthday | false    | 生日優惠 |
    Then 回應狀態碼應為 200
    And 專案 "保留時間應用" 生效中欄位 "nickname" 的 added_at 應維持原值

  Scenario: 專案清單包含各應用專案的欄位申請
    Given 開發者 "Alice" 已建立專案 "Alice-1"
    And 開發者 "Alice" 已建立含欄位授權的專案 "清單欄位應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    When 開發者 "Alice" 取得自己的專案清單
    Then 清單中專案 "清單欄位應用" 的待審欄位應為 "nickname"
    And 清單中專案 "Alice-1" 的生效中與待審欄位應為空陣列

  Scenario: 縮減一個應用專案的欄位不影響其他應用專案，並撤下本專案先前的待審申請
    Given 開發者 "Alice" 已建立含欄位授權的專案 "甲應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 專案 "甲應用" 的欄位申請已核准上線
    And 開發者 "Alice" 已建立含欄位授權的專案 "乙應用"，欄位為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 專案 "乙應用" 的欄位申請已核准上線
    When 開發者 "Alice" 更新已上線專案 "乙應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |
    Then 回應的欄位變更狀態應為 "PendingReview"
    When 開發者 "Alice" 更新已上線專案 "甲應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |
    Then 回應的欄位變更狀態應為 "PendingReview"
    When 開發者 "Alice" 更新已上線專案 "甲應用" 的欄位設定為：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    Then 回應的欄位變更狀態應為 "None"
    And 回應的待審欄位應有 0 筆
    And 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
    When 開發者 "Alice" 檢視專案 "乙應用"
    Then 回應的生效中欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
    And 回應的待審欄位應包含：
      | field    | required | purpose  |
      | nickname | true     | 顯示暱稱 |
      | email    | false    | 寄通知信 |
      | birthday | false    | 生日優惠 |
