#!/bin/sh
# 用法：（無參數）啟動 slapd；restore <slapcat 匯出檔> 在空的資料 volume 上還原後結束。
set -eu
# ponytail: 容器的 nofile 上限常是百萬級，slapd 會依此配置大量記憶體。
ulimit -n 1024

BASE=dc=auth,dc=1111,dc=com.tw
CONF=/etc/ldap/slapd.d
DATA=/var/lib/ldap
PKI=/var/lib/ldap-pki
CLIENT=/ldap-client
WORK=$(mktemp -d)
mkdir -p "$CONF" "$DATA" "$PKI" "$CLIENT" /var/run/slapd

# CA：首次產生後保留；伺服器憑證每次啟動重簽，避免到期。
if [ ! -s "$PKI/ca.key" ]; then
  openssl req -x509 -newkey rsa:3072 -nodes -days 7300 -subj "/CN=auth-platform LDAP CA" \
    -addext "basicConstraints=critical,CA:TRUE" -addext "keyUsage=critical,keyCertSign,cRLSign" \
    -keyout "$WORK/ca.key" -out "$PKI/ca.crt" 2>/dev/null
  mv "$WORK/ca.key" "$PKI/ca.key"
fi
# IP:127.0.0.1 供容器內與 host 測試用；不放 localhost：libldap 會把它換成本機 FQDN 再比對，永遠不符。
printf 'subjectAltName=DNS:openldap,IP:127.0.0.1\nextendedKeyUsage=serverAuth\nbasicConstraints=CA:FALSE\n' >"$WORK/ext"
openssl req -new -newkey rsa:2048 -nodes -subj /CN=openldap -keyout "$PKI/server.key" -out "$WORK/server.csr" 2>/dev/null
openssl x509 -req -in "$WORK/server.csr" -CA "$PKI/ca.crt" -CAkey "$PKI/ca.key" -set_serial "0x$(openssl rand -hex 16)" \
  -days 825 -extfile "$WORK/ext" -out "$PKI/server.crt" 2>/dev/null

# identity-api 只掛這個 volume：CA 公開憑證與服務帳號密碼。
cp "$PKI/ca.crt" "$CLIENT/ca.crt"
if [ -n "${LDAP_SERVICE_PASSWORD:-}" ]; then
  rm -f "$CLIENT/service-password"
  printf '%s' "$LDAP_SERVICE_PASSWORD" >"$CLIENT/service-password"
elif [ ! -s "$CLIENT/service-password" ]; then
  printf '%s' "$(openssl rand -base64 24)" >"$CLIENT/service-password"
fi
# appuser（identity-api）須讀得到；此 volume 只掛給 openldap 與 identity-api。
chmod 755 "$CLIENT"
chmod 444 "$CLIENT/ca.crt" "$CLIENT/service-password"

rm -rf "${CONF:?}"/*
sed "s/@BASE@/$BASE/g" /opt/openldap/config.ldif >"$WORK/config.ldif"
slapadd -n 0 -F "$CONF" -l "$WORK/config.ldif"

# 載入期間留標記：slapadd 失敗時自己清檔，被 SIGKILL 或斷電則靠下次啟動辨認。
MARK=$DATA/.loading
load_data() { # $1 = LDIF，$2 = init|restore
  echo "$2" >"$MARK"
  slapadd -n 1 -F "$CONF" -l "$1" || { rm -f "$DATA"/*.mdb "$MARK"; exit 1; }
  rm -f "$MARK"
}

if [ -e "$MARK" ]; then
  if [ "$(cat "$MARK")" = restore ]; then
    echo "上次還原中斷，目錄不完整：請刪除資料 volume 後重做還原。" >&2
    exit 1
  fi
  rm -f "$DATA"/*.mdb "$MARK" # 首次載入中斷：清掉重載
fi

if [ "${1:-}" = restore ]; then
  [ ! -e "$DATA/data.mdb" ] || { echo "資料 volume 不是空的，拒絕還原。" >&2; exit 1; }
  load_data "$2" restore
  chown -R openldap:openldap "$CONF" "$DATA"
  exit 0
fi

if [ ! -e "$DATA/data.mdb" ]; then
  # ppm：四類字元各至少 1 個；class-special＝ASCII 標點 32 個（不含空白）。
  PPM=$(base64 -w0 <<'PPMCONF'
minQuality 4
checkRDN 0
forbiddenChars
maxConsecutivePerClass 0
useCracklib 0
class-upperCase ABCDEFGHIJKLMNOPQRSTUVWXYZ 1 1
class-lowerCase abcdefghijklmnopqrstuvwxyz 1 1
class-digit 0123456789 1 1
class-special !"#$%&'()*+,-./:;<=>?@[\]^_`{|}~ 1 1
PPMCONF
)
  sed -e "s/@BASE@/$BASE/g" -e "s|@PPM@|$PPM|" /opt/openldap/data.ldif >"$WORK/data.ldif"
  load_data "$WORK/data.ldif" init
fi

HASH=$(slappasswd -n -T "$CLIENT/service-password" 2>/dev/null)
# 服務帳號密碼以 $CLIENT 的值為準（首次啟動、還原、以環境變數輪替都適用）。
printf 'dn: cn=identity-api,ou=services,%s\nchangetype: modify\nreplace: userPassword\nuserPassword: %s\n' \
  "$BASE" "$HASH" | slapmodify -n 1 -F "$CONF"

rm -rf "$WORK"
chown -R openldap:openldap "$CONF" "$DATA" "$PKI" /var/run/slapd
chmod 700 "$PKI"
# 日誌 256（stats）：記連線與操作，不含密碼。
exec slapd -d 256 -h "ldaps:/// ldapi:///" -u openldap -g openldap -F "$CONF"
