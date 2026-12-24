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

  Scenario: 首次載入被強制中斷後重新啟動會重新載入
    Given 一個首次載入中斷、只有部分條目的資料 volume
    When 以該 volume 啟動 openldap
    Then 服務帳號應能 bind

  Scenario: 還原被強制中斷後拒絕啟動
    Given 一個還原中斷、只有部分條目的資料 volume
    Then 以該 volume 啟動 openldap 應失敗並提示重做還原
