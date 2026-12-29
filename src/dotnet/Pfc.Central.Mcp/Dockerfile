# SPDX-License-Identifier: GPL-3.0-only
# MCP server for the library API of PfC Central (docs/mcp-server.md).
# Build from the folder src/dotnet:
#   docker build -f Pfc.Central.Mcp/Dockerfile -t pfc-central-mcp .
# "docker run -i" talks over standard input and output; the argument --http listens on port 8080.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
WORKDIR /src
COPY global.json Directory.Build.props Directory.Build.targets ./
COPY Pfc.Domain/Pfc.Domain.csproj Pfc.Domain/
COPY Pfc.Central.Contracts/Pfc.Central.Contracts.csproj Pfc.Central.Contracts/
COPY Pfc.Central.Mcp/Pfc.Central.Mcp.csproj Pfc.Central.Mcp/
RUN dotnet restore Pfc.Central.Mcp/Pfc.Central.Mcp.csproj
COPY Pfc.Domain/ Pfc.Domain/
COPY Pfc.Central.Contracts/ Pfc.Central.Contracts/
COPY Pfc.Central.Mcp/ Pfc.Central.Mcp/
RUN dotnet publish Pfc.Central.Mcp/Pfc.Central.Mcp.csproj -c Release -o /app --no-restore -p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "pfc-central-mcp.dll"]
