# 建置內容為專案根目錄（需要一併帶入 apps/auth-shared）：docker build -f apps/identity-api/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY apps/auth-shared/AuthShared.csproj apps/auth-shared/
COPY apps/identity-api/IdentityApi.csproj apps/identity-api/
RUN dotnet restore apps/identity-api/IdentityApi.csproj
COPY apps/auth-shared apps/auth-shared
COPY apps/identity-api apps/identity-api
RUN dotnet publish apps/identity-api/IdentityApi.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl libldap2 \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --no-create-home --shell /usr/sbin/nologin appuser \
    && mkdir -p /keys/dp /keys/auth \
    && chown -R appuser /keys
COPY --from=build /app .
USER appuser
# 8080：會員中心 API；8091：授權伺服器端點（對外的 auth 網域，ADR 0013 併入同一個服務後仍保留獨立埠號）。
ENV ASPNETCORE_URLS=http://+:8080;http://+:8091
EXPOSE 8080 8091
ENTRYPOINT ["dotnet", "IdentityApi.dll"]
