@directory
Feature: 目錄備份與還原
  身為部署者
  我希望能以 slapcat 備份並還原目錄
  以便災難復原後平台記錄的 entryUUID 仍然對得上

  # 規格：docs/specs/openldap-integration.md §2.1；§14 必驗 9（#120）。

  Scenario: 還原到全新 volume 後帳號維持原狀
    Given 以自建映像啟動 OpenLDAP
    And 目錄中有一個改過密碼的員工與一個持臨時密碼的員工
    When 以 slapcat 匯出目錄
    And 在全新的 volume 上還原該匯出檔
    Then 兩個條目的 entryUUID、pwdChangedTime 與 pwdReset 應與匯出前相同
    And 兩人都能以原密碼 bind
    And 改過密碼的員工改回舊密碼仍應被擋
