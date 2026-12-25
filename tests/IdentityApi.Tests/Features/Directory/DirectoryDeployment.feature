@deployment
Feature: OpenLDAP 部署
  身為部署者
  我希望用 compose 就能起一套只在內部網路、以 TLS 保護的 OpenLDAP
  以便員工帳號的密碼有安全的存放處，且多個 worktree 可以並存

  # 規格：docs/specs/openldap-integration.md §2.1、§14（#120）。
  # 本檔檢查 compose 編排與版控內容；需要啟動服務時只用獨立的專案名稱、指定埠段（預設 26000–31999 依 worktree 分段，或以 LDAP_TEST_PORT_BASE 指定起點）與網段 10.201.120、10.201.121（或以 LDAP_TEST_NET_PREFIX_1／_2 指定）。

  Scenario: compose 啟動後 OpenLDAP 可用且不對外開 port
    Given 以獨立的 compose 專案名稱啟動 openldap
    Then openldap 服務應為健康
    And openldap 服務不應對主機公開任何 port
    And openldap 的資料與設定應各自存放在具名 volume

  Scenario: 重建容器後目錄資料仍在
    Given 以獨立的 compose 專案名稱啟動 openldap
    And 目錄中有一個測試員工條目
    When 移除並重新建立 openldap 容器，保留 volume
    Then 該條目的 entryUUID 應與重建前相同
    And 以該條目原密碼 bind 應成功
    And 伺服器憑證應由重建前的同一個 CA 簽發

  @slow
  Scenario: identity-api 容器能經 LDAPS 連上並完成 bind 與改密碼
    Given 以獨立的 compose 專案名稱啟動 openldap
    And 目錄中有一個測試員工條目
    When 在以 identity-api 映像建立的容器中，經 LDAPS 以服務名連上 openldap
    Then 服務帳號 bind 應成功
    And 測試員工以本人身分 bind 並改密碼應成功
    And 以新密碼 bind 應成功

  Scenario: identity-api 不依賴 openldap 啟動
    When 解析 compose 編排
    Then identity-api 的 depends_on 不應包含 openldap

  @slow
  Scenario: 兩個 worktree 以不同 port 與網段同時啟動
    Given 第一套以 AUTH_NET_PREFIX "10.201.120" 與一組測試 port 設定啟動
    And 第二套以 AUTH_NET_PREFIX "10.201.121" 與另一組不重複的 port 設定啟動
    Then 兩套有健康檢查的服務都應為健康，其餘都應在執行中
    And 兩套公開到主機的 port 應全部不重複
    And 兩套的網段、容器與 volume 應各自獨立
    And 兩套的授權伺服器 Discovery 回傳的 issuer 應各自對應自己的 port

  Scenario: 未指定 port 與網段時維持現行預設
    When 在不設定任何 port 與網段變數下解析 compose 編排
    Then 公開到主機的 port 應為 "1025,8025,8026,8080,8091,8092,8093"
    And 網段應為 "10.201.112.0/24"
    And 套用 demo、e2e 覆寫檔後仍可解析

  Scenario: 以環境變數覆寫服務帳號密碼
    Given 以環境變數指定服務帳號密碼啟動 openldap
    Then 服務帳號以指定的值應能 bind
    When 換一個環境變數值重建 openldap
    Then 服務帳號以指定的值應能 bind
    And 舊的值應被拒

  Scenario: 服務憑證與私鑰不進版控
    When 檢查 Git 追蹤的檔案與解析前的 compose 編排
    Then 版控中不應有任何 CA 或伺服器私鑰
    And compose 編排與版控中不應有 LDAP 服務帳號密碼的值
    And 兩套獨立啟動的 openldap，服務帳號密碼應不相同
    And identity-api 的容器不應掛載任何 CA 或伺服器私鑰
    And openldap 映像的建置層不應含有私鑰或密碼
