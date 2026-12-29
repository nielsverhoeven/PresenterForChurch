# SPDX-License-Identifier: GPL-3.0-only
# PfC Central: the central library server (design/08-central-server.md).
# Build from the folder src/dotnet:
#   docker build -f Pfc.Central/Dockerfile -t pfc-central .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.targets ./
COPY Pfc.Domain/Pfc.Domain.csproj Pfc.Domain/
COPY Pfc.Import.Songs/Pfc.Import.Songs.csproj Pfc.Import.Songs/
COPY Pfc.Bibles.Catalog/Pfc.Bibles.Catalog.csproj Pfc.Bibles.Catalog/
COPY Pfc.Central.Contracts/Pfc.Central.Contracts.csproj Pfc.Central.Contracts/
COPY Pfc.Central/Pfc.Central.csproj Pfc.Central/
RUN dotnet restore Pfc.Central/Pfc.Central.csproj
COPY Pfc.Domain/ Pfc.Domain/
COPY Pfc.Import.Songs/ Pfc.Import.Songs/
COPY Pfc.Bibles.Catalog/ Pfc.Bibles.Catalog/
COPY Pfc.Central.Contracts/ Pfc.Central.Contracts/
COPY Pfc.Central/ Pfc.Central/
RUN dotnet publish Pfc.Central/Pfc.Central.csproj -c Release -o /app --no-restore -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
# /data holds the database (SQLite), the files and the cookie keys: mount a volume there.
RUN mkdir /data && chown $APP_UID /data
VOLUME /data
ENV ASPNETCORE_HTTP_PORTS=8080 \
    ASPNETCORE_HTTPS_PORT=443 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    Central__DataDirectory=/data \
    Central__TrustForwardedHeaders=true
EXPOSE 8080
USER $APP_UID
HEALTHCHECK --interval=30s --timeout=5s --start-period=30s --retries=3 CMD ["dotnet", "pfc-central.dll", "--healthcheck"]
ENTRYPOINT ["dotnet", "pfc-central.dll"]
