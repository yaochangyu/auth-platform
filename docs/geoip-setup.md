# GeoIP 資料庫設定（登入紀錄的地理位置）

identity-api 的登入紀錄以本機 MaxMind **GeoLite2-City** 資料庫查詢國家與城市（見 ADR 0012）。資料庫檔案 `GeoLite2-City.mmdb` **不進 Git**（已列入 `.gitignore` 的 `*.mmdb`）。

## 缺檔時的行為

- 設定 `GeoIp:DatabasePath` 未填、檔案不存在或無法讀取：啟動時記一筆警告，之後所有登入紀錄的地點為「未知」，**登入不受影響**。
- 查不到某個 IP（例如內網位址）：該筆紀錄的地點為「未知」。

## 取得資料庫

1. 到 MaxMind 註冊免費帳號並同意 GeoLite2 使用條款：<https://www.maxmind.com/en/geolite2/signup>
2. 在帳號後台產生 License Key（Account → Manage License Keys）。
3. 下載 `GeoLite2-City`（Download Files → GeoLite2 City → Download GZIP 或 `mmdb`），解壓縮取得 `GeoLite2-City.mmdb`。
   也可用 MaxMind 官方的 `geoipupdate` 工具自動下載與更新（需要帳號 ID 與 License Key，不要寫進 Git）。

## 指定路徑

以設定指定檔案路徑（環境變數寫法）：

```
GeoIp__DatabasePath=/data/geoip/GeoLite2-City.mmdb
```

使用 docker compose 時，把檔案放在主機目錄並掛載到 identity-api 容器（唯讀），再設定上述環境變數。

## 更新

GeoLite2 約每週更新兩次（週二、週五）。建議每週更新一次：以新檔取代舊檔後**重啟 identity-api**（資料庫於啟動時載入）。

## 隱私

登入紀錄含完整 IP 與城市，屬個資：僅會員本人可查、保留 90 天、帳號刪除時一併清除；應用程式日誌不得記錄完整 IP。
