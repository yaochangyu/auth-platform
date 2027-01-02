Feature: 社群登入：Apple 設定註冊與 Fail-Closed
  身為維運人員
  我希望透過環境變數或 .p8 檔案安全地設定 Apple 登入，且任何設定錯誤在啟動期即 Fail-Closed
  以便執行期不會因金鑰錯誤爆發 500，且絕不靜默回退或外洩私鑰

  Scenario: 以 PrivateKeyFile 啟用 Apple，主機可正常啟動、出現在清單、授權參數正確且完成 form_post 換票登入
    Given 初始化測試伺服器，並以 PrivateKeyFile 啟用社群登入提供者 "apple"
    And 假提供者的 Apple 使用者為 sub "a-cfg-file"、email "apple-file@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "apple"
    When 瀏覽器開始以 "apple" 社群登入，returnUrl 為 "https://member.1111.com.tw/profile"
    Then 回應狀態碼應為 302
    And 導向的網址應為假提供者的授權端點
    And 授權網址的 client_id 應為 Apple Client ID，response_type 為 "code"，response_mode 為 "form_post"，scope 包含 "openid"、"email"、"name"
    And 授權網址的 redirect_uri 應為本站 "apple" 的回呼端點
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"檔案","lastName":"金鑰"}}
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 假提供者應已驗證過 ES256 client_secret JWT
    And 啟動日誌不應包含 Apple 私鑰內容

  Scenario: 以含字面換行的 PrivateKey 啟用 Apple，可正常完成 form_post 登入
    Given 初始化測試伺服器，並以含字面換行的 PrivateKey 啟用社群登入提供者 "apple"
    And 假提供者的 Apple 使用者為 sub "a-cfg-1"、email "apple-newline@example.com"、email_verified 為 布林 true、is_private_email 為 布林 false
    When 瀏覽器完成 Apple form_post 登入，returnUrl 為 "https://member.1111.com.tw/profile"，首次授權 user 為 {"name":{"firstName":"小華","lastName":"林"}}
    Then 回應狀態碼應為 302
    And 導向的網址應為 "https://member.1111.com.tw/profile"
    And 回應應發行 Session Cookie
    And 假提供者應已驗證過 ES256 client_secret JWT
    And 啟動日誌不應包含 Apple 私鑰內容

  Scenario: 以預設端點啟用 Apple，主機可正常啟動並以通用 OIDC 註冊
    Given 初始化測試伺服器，並以提供者的預設端點啟用社群登入提供者 "apple"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應只包含 "apple"
    And Apple 應以通用 OIDC 註冊，Issuer 為 "https://appleid.apple.com"，回呼端點為 "/api/v1/auth/external/apple/callback"，並包含 scope "openid email name"
    And 啟動日誌不應包含 Apple 私鑰內容

  Scenario: Apple Enabled 為 false 時不啟用且不產生設定錯誤警告
    Given 初始化測試伺服器，並停用社群登入提供者 "apple"
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應為空
    When 瀏覽器開始以 "apple" 社群登入
    Then 回應狀態碼應為 404
    When 已登入會員呼叫 Apple 綁定端點
    Then 回應狀態碼應為 404
    And 啟動日誌不應包含 Apple 設定警告
    And 啟動日誌不應包含 Apple 私鑰內容

  Scenario Outline: Apple 設定不完整或私鑰無效時 Fail-Closed，視同未啟用且記錄警告不外洩私鑰
    Given 初始化測試伺服器，並以無效的 Apple 設定啟用：<無效狀況>
    When 前端查詢社群登入提供者清單
    Then 回應狀態碼應為 200
    And 提供者清單應為空
    When 瀏覽器開始以 "apple" 社群登入
    Then 回應狀態碼應為 404
    When 已登入會員呼叫 Apple 綁定端點
    Then 回應狀態碼應為 404
    And 啟動日誌應包含 Apple 設定無效的警告
    And 啟動日誌不應包含 Apple 私鑰內容

    Examples:
      | 無效狀況                                               |
      | 缺少 ClientId                                          |
      | 缺少 TeamId                                            |
      | 缺少 KeyId                                             |
      | 缺少私鑰                                               |
      | 無效的私鑰格式                                         |
      | RSA 私鑰而非 ECDSA P-256                               |
      | ECDSA P-384 私鑰而非 P-256                             |
      | ECDSA secp256k1（256 位元但非 P-256）私鑰              |
      | Issuer 格式無效（非 URI）                              |
      | Issuer 非 http 或 https 協定                           |
      | PrivateKeyFile 指向不存在的檔案，即使同時設有有效 PrivateKey |
      | PrivateKeyFile 內容無效，即使同時設有有效 PrivateKey     |
