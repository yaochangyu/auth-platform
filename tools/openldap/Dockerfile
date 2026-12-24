# 自建 OpenLDAP（#120）：Debian trixie 的 slapd-contrib 含 ppm.so。建置層不含任何私鑰或密碼。
FROM debian:trixie-slim
# no_configuration：安裝時不產生預設目錄（含隨機管理密碼雜湊），設定一律由 entrypoint 產生。
RUN echo "slapd slapd/no_configuration boolean true" | debconf-set-selections \
    && apt-get update \
    && DEBIAN_FRONTEND=noninteractive apt-get install -y --no-install-recommends slapd slapd-contrib ldap-utils openssl \
    && rm -rf /var/lib/apt/lists/* /etc/ldap/slapd.d/* /var/lib/ldap/*
COPY config.ldif data.ldif /opt/openldap/
COPY --chmod=755 entrypoint.sh /usr/local/bin/entrypoint.sh
EXPOSE 636
ENTRYPOINT ["entrypoint.sh"]
