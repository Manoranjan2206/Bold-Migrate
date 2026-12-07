# Multi-stage Dockerfile for Bold Migrate (.NET 10 ASP.NET Core single service)

# Stage 1: Build
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /source

# Copy solution and project files first to leverage Docker layer caching
COPY BoldMigrate.slnx ./
COPY src/BoldMigrate.Core/BoldMigrate.Core.csproj src/BoldMigrate.Core/
COPY src/BoldMigrate.Infrastructure/BoldMigrate.Infrastructure.csproj src/BoldMigrate.Infrastructure/
COPY src/BoldMigrate.Engine/BoldMigrate.Engine.csproj src/BoldMigrate.Engine/
COPY src/BoldMigrate.Workers.Protocol/BoldMigrate.Workers.Protocol.csproj src/BoldMigrate.Workers.Protocol/
COPY src/BoldMigrate.Workers.Word/BoldMigrate.Workers.Word.csproj src/BoldMigrate.Workers.Word/
COPY src/BoldMigrate.Workers.Ppt/BoldMigrate.Workers.Ppt.csproj src/BoldMigrate.Workers.Ppt/
COPY src/BoldMigrate.Api/BoldMigrate.Api.csproj src/BoldMigrate.Api/
COPY tests/BoldMigrate.Core.Tests/BoldMigrate.Core.Tests.csproj tests/BoldMigrate.Core.Tests/
COPY tests/BoldMigrate.Engine.Tests/BoldMigrate.Engine.Tests.csproj tests/BoldMigrate.Engine.Tests/
COPY tests/BoldMigrate.Api.Tests/BoldMigrate.Api.Tests.csproj tests/BoldMigrate.Api.Tests/

# Restore dependencies
RUN dotnet restore src/BoldMigrate.Api/BoldMigrate.Api.csproj \
    && dotnet restore src/BoldMigrate.Workers.Word/BoldMigrate.Workers.Word.csproj \
    && dotnet restore src/BoldMigrate.Workers.Ppt/BoldMigrate.Workers.Ppt.csproj

# Copy all source files, data, and linked Office converter cores
COPY src/ src/
COPY data/ data/
COPY converters/ converters/

# Publish single service release and out-of-process Office workers (isolated subdirectories
# prevent Word's Syncfusion 16.x / legacy assemblies from colliding with Ppt's Syncfusion 28.2.3).
WORKDIR /source/src/BoldMigrate.Api
RUN dotnet publish -c Release -o /app/publish /p:UseAppHost=false \
    && dotnet publish ../BoldMigrate.Workers.Word/BoldMigrate.Workers.Word.csproj -c Release -o /app/publish/office-workers/word \
    && dotnet publish ../BoldMigrate.Workers.Ppt/BoldMigrate.Workers.Ppt.csproj -c Release -o /app/publish/office-workers/ppt

# Stage 2: Runtime
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app

# Ensure dependencies are available for Playwright Chromium headless, GDI+ rendering, NTLM auth, and healthcheck
RUN apt-get update && apt-get install -y --no-install-recommends \
    curl \
    gss-ntlmssp \
    libgdiplus \
    fontconfig \
    libnss3 \
    libnspr4 \
    libatk1.0-0 \
    libatk-bridge2.0-0 \
    libcups2 \
    libdrm2 \
    libxkbcommon0 \
    libxcomposite1 \
    libxdamage1 \
    libxfixes3 \
    libxrandr2 \
    libgbm1 \
    libpango-1.0-0 \
    libcairo2 \
    fonts-liberation \
    && rm -rf /var/lib/apt/lists/* \
    && mkdir -p /app/data /app/staging

# Copy published application from build stage
COPY --from=build /app/publish ./
COPY data/compatibility-rules.json ./data/

# Pre-install Playwright Chromium for headless Step 4 validation & run as non-root user
ENV PLAYWRIGHT_BROWSERS_PATH=/ms-playwright
RUN if [ -x /app/.playwright/node/linux-x64/node ]; then \
        /app/.playwright/node/linux-x64/node /app/.playwright/package/cli.js install chromium; \
    elif [ -x /app/.playwright/node/linux-arm64/node ]; then \
        /app/.playwright/node/linux-arm64/node /app/.playwright/package/cli.js install chromium; \
    fi \
    && groupadd -r boldmigrate \
    && useradd -r -g boldmigrate -m -d /home/boldmigrate boldmigrate \
    && mkdir -p /app/data /app/staging /app/logs /ms-playwright \
    && if [ -f /app/office-workers/word/BoldMigrate.Workers.Word ]; then chmod 0755 /app/office-workers/word/BoldMigrate.Workers.Word; fi \
    && if [ -f /app/office-workers/ppt/BoldMigrate.Workers.Ppt ]; then chmod 0755 /app/office-workers/ppt/BoldMigrate.Workers.Ppt; fi \
    && chown -R boldmigrate:boldmigrate /app /ms-playwright

USER boldmigrate

# Environment settings
ENV ASPNETCORE_URLS=http://+:8080
ENV ASPNETCORE_ENVIRONMENT=Production
ENV BoldMigrate__StagingRootPath=/app/staging
ENV BoldMigrate__DatabasePath=/app/data/boldmigrate.db
ENV BoldMigrate__LogsPath=/app/logs

EXPOSE 8080

ENTRYPOINT ["dotnet", "BoldMigrate.dll"]
