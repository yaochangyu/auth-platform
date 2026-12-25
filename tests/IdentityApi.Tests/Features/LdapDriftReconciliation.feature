@ldap @ldap-drift-sync @isolated
Feature: 定期比對發現平台外的 OpenLDAP 變更並依規格處置
  身為平台維運與安全機制
  我希望背景工作每 5 分鐘定期比對資料庫與 OpenLDAP 的員工條目
  以便在平台外直接異動 OpenLDAP 時能即時發現並依 §9 處置，維持兩邊一致性

  # #128；規格 docs/specs/openldap-integration.md §9。

  Background:
    Given 隔離環境啟動的測試伺服器、OpenLDAP 與假時鐘

  Scenario: 平台外修改 LDAP 密碼使 pwdChangedTime 比鏡像新時，定期比對撤銷 Session、更新鏡像並寫入 ldap.drift 稽核
    Given 定期比對測試已存在 Active LDAP 員工 "drift.pwd@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 修改 "drift.pwd@1111.com.tw" 的密碼為 "Outside@2026!"
    And 推進定期比對假時鐘 5 分鐘
    Then 定期比對後 "drift.pwd@1111.com.tw" 的舊 Session 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.pwd@1111.com.tw" 的資料庫鏡像 PasswordChangedAt 應已更新為與 OpenLDAP 一致
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.pwd@1111.com.tw"

  Scenario: 平台外刪除 LDAP 條目或 entryUUID 不符時，定期比對撤銷 Session 與寫入 ldap.drift 稽核，但不自動停用或重建
    Given 定期比對測試已存在 Active LDAP 員工 "drift.missing@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 刪除 "drift.missing@1111.com.tw" 的條目
    And 推進定期比對假時鐘 5 分鐘
    Then 定期比對後 "drift.missing@1111.com.tw" 的舊 Session 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.missing@1111.com.tw" 的資料庫狀態應維持 "Active"
    And 定期比對後 OpenLDAP 不應自動重建 "drift.missing@1111.com.tw" 的條目
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.missing@1111.com.tw"

  Scenario: 資料庫為 Suspended 但 OpenLDAP 缺少 pwdEndTime 時，定期比對補寫 pwdEndTime 使 bind 失敗
    Given 定期比對測試已存在 Suspended LDAP 員工但 OpenLDAP 尚未有 pwdEndTime："drift.suspend@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 推進定期比對假時鐘 5 分鐘
    Then 定期比對後 OpenLDAP 中 "drift.suspend@1111.com.tw" 應已補寫 pwdEndTime
    And 以 "drift.suspend@1111.com.tw" 與密碼 "Ld@pPass2026!" 向定期比對測試 OpenLDAP bind 應失敗

  Scenario: 資料庫為 Active 但平台外於 OpenLDAP 加上 pwdEndTime 時，定期比對撤銷 Session 與寫入 ldap.drift 稽核，不自動清除 pwdEndTime
    Given 定期比對測試已存在 Active LDAP 員工 "drift.active.end@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    And 該員工在平台持有有效登入 Session
    When 平台外直接於 OpenLDAP 為 "drift.active.end@1111.com.tw" 加上 pwdEndTime
    And 推進定期比對假時鐘 5 分鐘
    Then 定期比對後 "drift.active.end@1111.com.tw" 的舊 Session 應已失效且 SecurityStamp 已輪替
    And 定期比對後 "drift.active.end@1111.com.tw" 的資料庫狀態應維持 "Active"
    And 定期比對後 OpenLDAP 中 "drift.active.end@1111.com.tw" 仍應保留 pwdEndTime
    And 定期比對後應有 1 筆 "ldap.drift" 稽核紀錄，對象為 "drift.active.end@1111.com.tw"

  Scenario: OpenLDAP 的 mail 與資料庫不符時，定期比對以資料庫 Email 覆寫 OpenLDAP mail
    Given 定期比對測試已存在 Active LDAP 員工 "drift.mail@1111.com.tw"，LDAP 密碼為 "Ld@pPass2026!"
    When 平台外直接於 OpenLDAP 將 "drift.mail@1111.com.tw" 的 mail 改為 "outside.wrong@1111.com.tw"
    And 推進定期比對假時鐘 5 分鐘
    Then 定期比對後 OpenLDAP 中該員工的 mail 應已覆寫回 "drift.mail@1111.com.tw"

  Scenario: OpenLDAP 有但資料庫沒有的孤兒條目，定期比對只記錄日誌，不寫入資料庫也不刪除 LDAP 條目
    Given 平台外於 OpenLDAP 存在資料庫沒有的孤兒條目 "orphan.staff@1111.com.tw"
    When 推進定期比對假時鐘 5 分鐘
    Then 定期比對後資料庫不應存在 Email 為 "orphan.staff@1111.com.tw" 的會員
    And 定期比對後 OpenLDAP 仍應保留孤兒條目 "orphan.staff@1111.com.tw"
