@ldap @ldap-drift-sync @isolated
Feature: 定期比對發現平台外的 OpenLDAP 變更並依規格處置
  身為平台維運與安全機制
  我希望背景工作每 5 分鐘定期比對資料庫與 OpenLDAP 的員工條目
  以便在平台外直接異動 OpenLDAP 時能即時發現並依 §9 處置，維持兩邊一致性

  # #128；規格 docs/specs/openldap-integration.md §9。

  Background:
    Given 隔離環境啟動的測試伺服器、OpenLDAP 與假時鐘
    And 定期比對對照組已存在兩邊一致的 LDAP 員工 "control.emp@1111.com.tw" 與資料庫會員 "control.db@1111.com.tw"，各有有效 Session

  Scenario: 平台外修改 LDAP 密碼使 pwdChangedTime 比鏡像新時，定期比對撤銷 Session 與第三方 Token、更新鏡像並寫入 ldap.drift 稽核，對照組不受影響
    Given 定期比對測試已存在 Active LDAP 員工 "drift.pwd@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 與第三方 Refresh Token
    When 平台外直接於 OpenLDAP 修改 "drift.pwd@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.pwd@1111.com.tw" 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.pwd@1111.com.tw" 的資料庫鏡像 PasswordChangedAt 應已更新為與 OpenLDAP 一致
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: 24 小時內平台外兩次修改 LDAP 密碼（不同的 pwdChangedTime）應寫入兩筆 ldap.drift 並兩次輪替 SecurityStamp，同一次變更再執行定期比對不重複記
    Given 定期比對測試已存在 Active LDAP 員工 "drift.pwd.twice@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 與第三方 Refresh Token
    When 平台外直接於 OpenLDAP 修改 "drift.pwd.twice@1111.com.tw" 的密碼為 "Outside1@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.pwd.twice@1111.com.tw" 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd.twice@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    When 記錄 "drift.pwd.twice@1111.com.tw" 目前的 SecurityStamp 並建立新的登入 Session
    And 未再修改密碼即推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd.twice@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    And 定期比對後 "drift.pwd.twice@1111.com.tw" 的最新 Session 應仍有效且 SecurityStamp 未變
    When 平台外直接於 OpenLDAP 再次修改 "drift.pwd.twice@1111.com.tw" 的密碼為 "Outside2@2026!"（pwdChangedTime 較前次更新）
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.pwd.twice@1111.com.tw" 的最新 Session 應已失效且 SecurityStamp 已再度輪替
    And 定期比對後應有 2 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd.twice@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    When 記錄 "drift.pwd.twice@1111.com.tw" 目前的 SecurityStamp，不建立新的 Session
    And 平台外直接於 OpenLDAP 再次修改 "drift.pwd.twice@1111.com.tw" 的密碼為 "Outside3@2026!"（pwdChangedTime 較前次更新）
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.pwd.twice@1111.com.tw" 的 SecurityStamp 應已再度輪替
    And 定期比對後應有 3 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd.twice@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"

  Scenario: 停權中員工的密碼被平台外變更時，定期比對仍更新鏡像、撤銷 Session 並寫入 ldap.drift 稽核，狀態維持 Suspended
    Given 定期比對測試已存在 Suspended LDAP 員工並已設 pwdEndTime："drift.susp.pwd@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 修改 "drift.susp.pwd@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.susp.pwd@1111.com.tw" 的舊 Session 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.susp.pwd@1111.com.tw" 的資料庫狀態應維持 "Suspended"
    And 定期比對後 "drift.susp.pwd@1111.com.tw" 的資料庫鏡像 PasswordChangedAt 應已更新為與 OpenLDAP 一致
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.susp.pwd@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: 平台外刪除 LDAP 條目時，定期比對每輪撤銷 Session 並於 24 小時內只寫 1 筆 ldap.drift 稽核，不自動停用或重建
    Given 定期比對測試已存在 Active LDAP 員工 "drift.missing@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 與第三方 Refresh Token
    When 平台外直接於 OpenLDAP 刪除 "drift.missing@1111.com.tw" 的條目
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.missing@1111.com.tw" 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.missing@1111.com.tw" 的資料庫狀態應維持 "Active"
    And 定期比對後 OpenLDAP 不應自動重建 "drift.missing@1111.com.tw" 的條目
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.missing@1111.com.tw" 且 reason 為 "entry_missing"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核
    When 為 "drift.missing@1111.com.tw" 建立新的登入 Session 後再推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.missing@1111.com.tw" 的最新 Session 應已失效
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.missing@1111.com.tw" 且 reason 為 "entry_missing"
    When 推進定期比對假時鐘 1440 分鐘並等待完成
    Then 定期比對後應有 2 筆 "ldap.drift" 稽核紀錄，對象為 "drift.missing@1111.com.tw" 且 reason 為 "entry_missing"

  Scenario: 平台外刪除後以相同 uid 重建條目使 entryUUID 不符時，定期比對撤銷 Session 與寫入 ldap.drift 稽核，且不改寫該條目
    Given 定期比對測試已存在 Active LDAP 員工 "drift.uuid@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 與第三方 Refresh Token
    When 平台外刪除 "drift.uuid@1111.com.tw" 並以相同 uid 重建 mail 為 "recreated@1111.com.tw" 的條目
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.uuid@1111.com.tw" 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 定期比對後該重建條目的 mail 仍應為 "recreated@1111.com.tw" 且無 pwdEndTime
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.uuid@1111.com.tw" 且 reason 為 "entry_uuid_mismatch"
    When 為 "drift.uuid@1111.com.tw" 建立新的登入 Session 後再推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.uuid@1111.com.tw" 的最新 Session 應已失效
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.uuid@1111.com.tw" 且 reason 為 "entry_uuid_mismatch"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: 資料庫為 Suspended 但 OpenLDAP 缺少 pwdEndTime 時，定期比對補寫 pwdEndTime 使 bind 因 49 失敗
    Given 定期比對測試已存在 Suspended LDAP 員工但 OpenLDAP 尚未有 pwdEndTime："drift.suspend@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 推進前以 "drift.suspend@1111.com.tw" 與密碼 "Ld@pPass2026!" 向定期比對測試 OpenLDAP bind 應成功
    When 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 OpenLDAP 中 "drift.suspend@1111.com.tw" 應已補寫 pwdEndTime
    And 以 "drift.suspend@1111.com.tw" 與密碼 "Ld@pPass2026!" 向定期比對測試 OpenLDAP bind 應因帳密錯誤 49 失敗
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: 資料庫為 Active 但平台外於 OpenLDAP 加上 pwdEndTime 時，定期比對撤銷 Session 並於 24 小時內只寫 1 筆 ldap.drift 稽核，不自動清除 pwdEndTime
    Given 定期比對測試已存在 Active LDAP 員工 "drift.active.end@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 為 "drift.active.end@1111.com.tw" 加上 pwdEndTime
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.active.end@1111.com.tw" 的舊 Session 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.active.end@1111.com.tw" 的資料庫狀態應維持 "Active"
    And 定期比對後 OpenLDAP 中 "drift.active.end@1111.com.tw" 仍應保留 pwdEndTime
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.active.end@1111.com.tw" 且 reason 為 "unexpected_pwd_end_time"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核
    When 為 "drift.active.end@1111.com.tw" 建立新的登入 Session 後再推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.active.end@1111.com.tw" 的最新 Session 應已失效
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.active.end@1111.com.tw" 且 reason 為 "unexpected_pwd_end_time"

  Scenario: OpenLDAP 的 mail 與資料庫不符時，定期比對以資料庫 Email 覆寫 OpenLDAP mail
    Given 定期比對測試已存在 Active LDAP 員工 "drift.mail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 平台外直接於 OpenLDAP 將 "drift.mail@1111.com.tw" 的 mail 改為 "outside.wrong@1111.com.tw"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 OpenLDAP 中該員工的 mail 應恰好為 "drift.mail@1111.com.tw"
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: 單一員工的 mail 寫入持續失敗時，不影響同一人的撤銷與其他員工的比對處置
    Given 定期比對測試已存在 Active LDAP 員工 "drift.badmail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 且資料庫 Email 被直接改為非 ASCII 的 "王小明@1111.com.tw"
    And 定期比對測試已存在 Active LDAP 員工 "drift.after.bad@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 修改 "drift.badmail@1111.com.tw" 的密碼為 "Outside@2026!"
    And 平台外直接於 OpenLDAP 修改 "drift.after.bad@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.badmail@1111.com.tw" 的最新 Session 應已失效且有 1 筆 "ldap.drift" 稽核
    And 定期比對後 "drift.after.bad@1111.com.tw" 的最新 Session 應已失效且有 1 筆 "ldap.drift" 稽核
    And 定期比對對照組的 Session 與 SecurityStamp 應完全未受影響且無 "ldap.drift" 稽核

  Scenario: OpenLDAP 有但資料庫沒有的孤兒條目，定期比對只記錄含 uid 的警告日誌，不寫入資料庫、不刪除 LDAP 條目且不寫 ldap.drift
    Given 平台外於 OpenLDAP 存在資料庫沒有的孤兒條目 "orphan.staff@1111.com.tw"
    When 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後資料庫不應存在 Email 為 "orphan.staff@1111.com.tw" 的會員
    And 定期比對後 OpenLDAP 仍應保留孤兒條目 "orphan.staff@1111.com.tw"
    And 定期比對後應有包含孤兒條目 uid 的警告日誌且無 "ldap.drift" 稽核

  Scenario: OpenLDAP 存在 uid 不是 GUID 的條目時，定期比對記警告並略過且日誌不含原始 DN，不中止整輪
    Given 平台外於 OpenLDAP 存在 uid 為 "not-a-guid" 的條目
    And 定期比對測試已存在 Active LDAP 員工 "drift.nonguid@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 修改 "drift.nonguid@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後應有略過無效 RDN 的警告日誌且不含 "not-a-guid"
    And 定期比對後 "drift.nonguid@1111.com.tw" 的最新 Session 應已失效且有 1 筆 "ldap.drift" 稽核

  Scenario: 條目存在但 entryUUID 不可讀時，定期比對整輪放棄且不誤撤銷員工 Session
    Given 定期比對測試已存在 Active LDAP 員工 "drift.noattr@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When OpenLDAP ACL 禁止服務帳號讀取 entryUUID
    And 推進定期比對假時鐘 5 分鐘並等待中止
    Then 定期比對後 "drift.noattr@1111.com.tw" 的最新 Session 應仍有效且 SecurityStamp 未變
    And 定期比對後應無 "ldap.drift" 稽核紀錄

  Scenario: OpenLDAP 停止時推進定期比對不應誤撤銷員工 Session 或寫入 ldap.drift
    Given 定期比對測試已存在 Active LDAP 員工 "drift.down@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 定期比對測試停止 OpenLDAP 服務
    And 推進定期比對假時鐘 5 分鐘並等待中止
    Then 定期比對後 "drift.down@1111.com.tw" 的最新 Session 應仍有效且 SecurityStamp 未變
    And 定期比對後應無 "ldap.drift" 稽核紀錄

  Scenario: 臨時密碼重設後執行一輪定期比對不應產生 ldap.drift
    Given 定期比對測試已存在超級管理員 "root@1111.com.tw"，密碼為 "P@ssw0rd2026!"
    And 定期比對測試已存在 Active LDAP 員工 "drift.after.reset@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 定期比對測試由 "root@1111.com.tw" 重設員工 "drift.after.reset@1111.com.tw" 的密碼
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後應無 "ldap.drift" 稽核紀錄

  Scenario: 多實例時由另一條連線持有 advisory lock，該輪不動作，釋放後下一輪才處理
    Given 定期比對測試已存在 Active LDAP 員工 "drift.lock@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    And 另一條資料庫連線已持有定期比對 advisory lock
    When 平台外直接於 OpenLDAP 修改 "drift.lock@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待略過
    Then 定期比對後 "drift.lock@1111.com.tw" 的最新 Session 應仍有效且無 "ldap.drift" 稽核
    When 釋放定期比對 advisory lock
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.lock@1111.com.tw" 的最新 Session 應已失效且有 1 筆 "ldap.drift" 稽核

  Scenario: 登入時同步平台外密碼變更因稽核寫入失敗回 503 後，稽核恢復並由定期比對補記 1 筆 ldap.drift
    Given 定期比對測試已存在 Active LDAP 員工 "drift.login.recover@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session 與第三方 Refresh Token
    When 平台外直接於 OpenLDAP 修改 "drift.login.recover@1111.com.tw" 的密碼為 "Outside@2026!"
    And 稽核表無法寫入時，以 "drift.login.recover@1111.com.tw" 與密碼 "Outside@2026!" 登入回傳 503
    And 稽核恢復後推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.login.recover@1111.com.tw" 的舊 Session 與第三方 Refresh Token 應已失效且 SecurityStamp 已輪替
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.login.recover@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"

  # #216：收斂稽核寫入前的保護。
  Scenario: 定期比對的稽核寫入失敗時整個員工處置回復，恢復後下一輪補記且逐欄正確
    Given 定期比對測試已存在 Active LDAP 員工 "drift.reject@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 記錄 "drift.reject@1111.com.tw" 目前的 SecurityStamp 並建立新的登入 Session
    And 寫入資料表 "audit_logs" 開始被拒絕
    And 平台外直接於 OpenLDAP 修改 "drift.reject@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.reject@1111.com.tw" 的最新 Session 應仍有效且 SecurityStamp 未變
    And 定期比對後應有 0 筆 "ldap.drift" 稽核紀錄，對象為 "drift.reject@1111.com.tw" 且 reason 為 "pwd_changed_time_newer"
    When 資料表 "audit_logs" 恢復可寫入
    And 推進定期比對假時鐘 5 分鐘並等待完成
    Then 定期比對後 "drift.reject@1111.com.tw" 的最新 Session 應已失效且 SecurityStamp 已再度輪替
    And 稽核紀錄 "ldap.drift" 逐欄應為
      | 欄位            | 值                                                  |
      | occurred_at     | 現在                                                |
      | actor_member_id | 00000000-0000-0000-0000-000000000000                |
      | client_ip       | system                                              |
      | target_type     | member                                              |
      | target_id       | {會員:drift.reject@1111.com.tw}                     |
      | before_json     | (無)                                                |
      | after_json      | (無)                                                |
      | details_json    | {"reason":"pwd_changed_time_newer","authSource":"ldap"} |
