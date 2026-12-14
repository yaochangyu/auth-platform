Feature: Data Protection 金鑰環必須持久化
  身為維運人員
  我希望非開發環境沒有設定金鑰目錄時，服務啟動就失敗
  以免重啟後已加密保存的 TOTP 密鑰與 Session Cookie 全數無法解密、會員無法登入

  Scenario Outline: 非開發環境未設定金鑰目錄：啟動失敗並說明原因
    When 以 "<環境>" 環境、金鑰目錄設定為 "<金鑰目錄>" 啟動 identity-api
    Then 啟動應失敗，訊息提到 "Auth:DataProtectionKeyDirectory"

    Examples:
      | 環境       | 金鑰目錄 |
      | Production |          |
      | Staging    |          |
      | Production | (空白)   |

  Scenario: 非開發環境有設定金鑰目錄：正常啟動，金鑰寫入該目錄
    When 以 "Production" 環境、金鑰目錄設定為 "(暫存目錄)" 啟動 identity-api
    Then 啟動應成功

  Scenario: 開發環境不強制設定
    When 以 "Development" 環境、金鑰目錄設定為 "" 啟動 identity-api
    Then 啟動應成功
