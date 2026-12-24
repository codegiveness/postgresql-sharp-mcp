FROM mcr.microsoft.com/dotnet/sdk:11.0@sha256:2a660309f71c98a08ed4f643fa97af262918c1ceb692121c05b08ad9b5e36e01 AS build
WORKDIR /source
COPY .editorconfig global.json Directory.Build.props Directory.Build.targets Directory.Packages.props nuget.config postgresql-sharp-mcp.slnx ./
COPY src/ ./src/
COPY README.md SECURITY.md CONTRIBUTING.md LICENSE THIRD-PARTY-NOTICES.md ./
COPY LICENSES/ ./LICENSES/
RUN dotnet restore src/PostgreSqlMcp/PostgreSqlMcp.csproj --locked-mode \
    && dotnet publish src/PostgreSqlMcp/PostgreSqlMcp.csproj -c Release --no-restore --no-self-contained -o /app

FROM mcr.microsoft.com/dotnet/runtime:11.0@sha256:2fc7f5d84632998be6127d62c7dc5ce1957153f2a2ef2ad005bee59143c5d41a
LABEL org.opencontainers.image.title="postgresql-sharp-mcp" \
      org.opencontainers.image.description="Database-agnostic PostgreSQL MCP server with live discovery and bounded per-call database selection using Npgsql." \
      org.opencontainers.image.source="https://github.com/codegiveness/postgresql-sharp-mcp" \
      org.opencontainers.image.licenses="MIT"
# Native GSS for Npgsql, plus shadow security updates absent from the pinned base (login.defs/passwd, CVE-2026-150246,
# fixed in 1:4.17.4-2ubuntu3.2). The base image also ships Canonical's Go service manager /usr/bin/pebble, which is not a
# dpkg package, is never started by this entrypoint and (Go stdlib 1.27.4 and golang.org/x/net 0.62.0, CVE-2026-97044 and
# others, fixed in 1.27.5 and 0.64.0) carries HIGH findings that cannot be fixed from inside this image, so it is removed.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 login.defs passwd \
    && rm -rf /var/lib/apt/lists/* /usr/bin/pebble
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "PostgreSqlMcp.dll"]
