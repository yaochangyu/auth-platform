FROM node:22-alpine AS web-build
WORKDIR /web
COPY apps/demo-hub/web/package.json ./
RUN npm install
COPY apps/demo-hub/web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api-build
WORKDIR /src
COPY apps/auth-shared/AuthShared.csproj apps/auth-shared/
COPY apps/demo-hub/DemoHub.csproj apps/demo-hub/
RUN dotnet restore apps/demo-hub/DemoHub.csproj
COPY apps/auth-shared apps/auth-shared
COPY apps/demo-hub apps/demo-hub
COPY --from=web-build /wwwroot apps/demo-hub/wwwroot
RUN dotnet publish apps/demo-hub/DemoHub.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends curl \
    && rm -rf /var/lib/apt/lists/* \
    && useradd --no-create-home --shell /usr/sbin/nologin appuser \
    && mkdir -p /keys/dp \
    && chown -R appuser /keys
COPY --from=api-build /app .
USER appuser
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "DemoHub.dll"]
