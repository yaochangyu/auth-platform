@administrator-management
Feature: 管理員角色異動的交易、並行與查詢次數
  身為維護平台的人
  我希望管理員資料存取的方式改變時，交易、並行保護與查詢次數不會悄悄退化
  以便重構後對外行為維持不變

  # #213：AdministratorHandler 的資料存取搬進 Repository 之前先補的保護。
  # root、second 是超級管理員；amy 是一般會員、bob 是管理員、carol 是超級管理員。

  Background:
    Given 全新資料庫上啟動的測試伺服器，可計算資料庫指令
    And 有超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有超級管理員 "second@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 初始設定資料庫有一位一般會員 "amy@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有管理員 "bob@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 有超級管理員 "carol@1111.com.tw"，密碼為 "P@ssw0rd2026!"

  Scenario Outline: 稽核寫不進去時業務變更、Session 撤銷、稽核與寄信佇列全部不留下
    Given 稽核資料表拒絕新增
    And 記下會員 "<對象>" 的現況並給予 2 個有效 Session
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 503
    And 會員 "<對象>" 的角色、SecurityStamp、更新時間與 Session 應維持原狀
    And 寄信佇列應為空
    And 稽核紀錄應有 0 筆
    And 應有 1 筆稽核寫入失敗的錯誤日誌，對象 "<對象>"、動作 "<稽核動作>"

    Examples:
      | 動作 | 對象              | 稽核動作           |
      | 指派 | amy@1111.com.tw   | admin.grant        |
      | 撤銷 | bob@1111.com.tw   | admin.revoke       |
      | 升級 | bob@1111.com.tw   | super_admin.grant  |
      | 降級 | carol@1111.com.tw | super_admin.revoke |

  Scenario Outline: 寄信佇列寫不進去時業務變更、Session 撤銷與稽核全部不留下
    Given 寄信佇列拒絕新增
    And 記下會員 "<對象>" 的現況並給予 2 個有效 Session
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 500
    And 會員 "<對象>" 的角色、SecurityStamp、更新時間與 Session 應維持原狀
    And 寄信佇列應為空
    And 稽核紀錄應有 0 筆

    Examples:
      | 動作 | 對象              |
      | 指派 | amy@1111.com.tw   |
      | 撤銷 | bob@1111.com.tw   |
      | 升級 | bob@1111.com.tw   |
      | 降級 | carol@1111.com.tw |

  # 對象用 bob（已是管理員）：沒拿到鎖卻繼續判斷時會回 409。用一般會員會被寫入前的交易檢查擋成 500，看不出差別。
  Scenario: 取不到角色鎖時不可繼續判斷對象，回 500
    Given 取得管理員角色鎖會失敗
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "bob@1111.com.tw"
    Then 回應狀態碼應為 500
    And 稽核紀錄應有 0 筆
    And 寄信佇列應為空

  # 由測試的另一條連線先持有 administrator-roles 的 advisory lock，兩個請求都在等待後才放開。
  Scenario Outline: 兩位超級管理員同時修改同一對象，只有一個成功
    Given 測試持有管理員角色鎖
    When 超級管理員 "root@1111.com.tw" 送出<動作> "<對象>"
    And 超級管理員 "second@1111.com.tw" 送出<動作> "<對象>"
    And 等到 2 個請求在等鎖後放開
    Then 併行回應應為一個 <成功碼> 與一個 409 "<錯誤>"
    And 會員 "<對象>" 的角色應為 "<角色>"
    And 稽核紀錄應有 1 筆
    And 寄信佇列應有 1 筆

    Examples:
      | 動作 | 對象              | 成功碼 | 錯誤                        | 角色        |
      | 指派 | amy@1111.com.tw   | 201    | already-administrator       | admin       |
      | 撤銷 | bob@1111.com.tw   | 204    | not-administrator           | member      |
      | 升級 | bob@1111.com.tw   | 201    | already-super-administrator | super_admin |
      | 降級 | carol@1111.com.tw | 204    | not-super-administrator     | admin       |

  # 測試的另一條連線改了顯示名稱但尚未提交：角色異動讀到舊值，寫入時卡在資料列鎖，等對方提交後才寫。
  Scenario: 角色異動只寫入自己改的欄位，不覆蓋同時間對同一會員的其他修改
    Given 另一條連線正在把 "amy@1111.com.tw" 的顯示名稱改為 "併行改名"
    When 超級管理員 "root@1111.com.tw" 送出指派 "amy@1111.com.tw"
    And 等到請求卡在資料列鎖後提交另一條連線
    Then 回應狀態碼應為 201
    And 會員 "amy@1111.com.tw" 的角色應為 "admin"
    And 會員 "amy@1111.com.tw" 的顯示名稱應為 "併行改名"

  Scenario: 管理員清單依建立時間排序，不是依寫入順序
    Given 會員 "carol@1111.com.tw" 的建立時間提早 30 天
    And 會員 "bob@1111.com.tw" 的建立時間提早 10 天
    When 超級管理員 "root@1111.com.tw" 持管理 Token 查詢管理員清單
    Then 管理員清單應依序為 "carol@1111.com.tw、bob@1111.com.tw、root@1111.com.tw、second@1111.com.tw"

  Scenario: 稽核資料表不存在時，不可異動的對象仍回該對象的錯誤
    Given 稽核資料表已不存在
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "bob@1111.com.tw"
    Then 回應狀態碼應為 409
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/already-administrator"

  # 上限是搬移前實測值，含授權政策與 Session 檢查；清單有 4 位管理員，逐筆查詢會超過。
  Scenario: 清單與搜尋的資料庫指令數不增加
    When 超級管理員 "root@1111.com.tw" 持管理 Token 查詢管理員清單
    And 開始計算資料庫指令
    When 超級管理員 "root@1111.com.tw" 持管理 Token 查詢管理員清單
    Then 回應狀態碼應為 200
    And 資料庫指令數不超過 3
    And 每個資料庫指令都可隨請求取消
    Given 開始計算資料庫指令
    When 管理員 "root@1111.com.tw" 以 Email "amy@1111.com.tw" 搜尋指派對象
    Then 回應狀態碼應為 200
    And 資料庫指令數不超過 3
    And 每個資料庫指令都可隨請求取消

  Scenario Outline: 角色異動的資料庫指令數不增加
    When 超級管理員 "root@1111.com.tw" 持管理 Token 查詢管理員清單
    And 記下會員 "<對象>" 的現況並給予 2 個有效 Session
    And 開始計算資料庫指令
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" <動作> "<對象>"
    Then 回應狀態碼應為 <成功碼>
    And 資料庫指令數不超過 <上限>
    And 每個資料庫指令都可隨請求取消
    And 會員 "<對象>" 的更新時間應已更新

    Examples:
      | 動作 | 對象              | 成功碼 | 上限 |
      | 指派 | amy@1111.com.tw   | 201    | 13   |
      | 撤銷 | bob@1111.com.tw   | 204    | 13   |
      | 升級 | bob@1111.com.tw   | 201    | 13   |
      | 降級 | carol@1111.com.tw | 204    | 13   |

  # ---- #216：收斂稽核寫入與稽核表檢查前的保護 ----

  Scenario: 稽核資料表不存在時，在任何寫入之前就回 503
    Given 稽核資料表已不存在
    And 寫入資料表 "outbox_messages" 會被拒絕
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 503
    And 錯誤類型應為 "https://auth.1111.com.tw/errors/audit-not-ready"

  # 角色指派的稽核表檢查依搜尋路徑找表（不指定 public.），寫入也是。
  Scenario: 稽核資料表在搜尋路徑的其他 schema 時，角色指派照常寫入
    Given 稽核資料表只存在於搜尋路徑上的其他 schema
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 201
    And 稽核紀錄應有 1 筆

  # 角色異動的來源 IP 原樣寫入，不像密碼事件會把 IPv4-mapped 位址轉回 IPv4。
  Scenario: 指派管理員的稽核逐欄內容
    Given 請求來源 IP 為 "::ffff:198.51.100.23"
    When 超級管理員 "root@1111.com.tw" 以密碼 "P@ssw0rd2026!" 指派 "amy@1111.com.tw"
    Then 回應狀態碼應為 201
    And 稽核紀錄 "admin.grant" 逐欄應為
      | 欄位            | 值                                                  |
      | occurred_at     | 現在                                                |
      | actor_member_id | {會員:root@1111.com.tw}                             |
      | client_ip       | ::ffff:198.51.100.23                                |
      | target_type     | member                                              |
      | target_id       | {會員:amy@1111.com.tw}                              |
      | before_json     | {"role":"member"}                                   |
      | after_json      | {"role":"admin"}                                    |
      | details_json    | {"email":"amy@1111.com.tw","authSource":"database"} |

  Scenario: 沒有交易時不可取角色鎖，也不可寫入依賴回復的稽核
    When 在沒有交易的情況下取角色鎖與寫入稽核
    Then 兩者都應被拒絕
    And 稽核紀錄應有 0 筆
