# The job executor image: an ASP.NET app that polls a controller for jobs, plus the toolchains jobs need
# (dotnet SDK, python, node, bash, git) and the OpenCode CLI for AI jobs. Build context: the repository root.

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json .editorconfig ./
COPY src/JobController.Contracts/JobController.Contracts.csproj src/JobController.Contracts/
COPY src/JobExecutor/JobExecutor.csproj src/JobExecutor/
RUN dotnet restore src/JobExecutor/JobExecutor.csproj
COPY src/JobController.Contracts/ src/JobController.Contracts/
COPY src/JobExecutor/ src/JobExecutor/
RUN dotnet publish src/JobExecutor/JobExecutor.csproj -c Release -o /app --no-restore

# ---- Node.js (>= 22.18 runs .ts files directly) ----
FROM node:24-slim AS node

# ---- runtime: the SDK image, so `dotnet run file.cs` tasks work ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends git python3 python3-pip python3-venv bash lua5.4 curl ca-certificates \
    && rm -rf /var/lib/apt/lists/*
COPY --from=node /usr/local/bin/node /usr/local/bin/node
COPY --from=node /usr/local/lib/node_modules /usr/local/lib/node_modules
RUN ln -s ../lib/node_modules/npm/bin/npm-cli.js /usr/local/bin/npm \
    && ln -s ../lib/node_modules/npm/bin/npx-cli.js /usr/local/bin/npx \
    && npm install -g opencode-ai \
    && npm cache clean --force

RUN useradd --create-home --uid 10001 executor \
    && mkdir /work && chown executor /work
USER executor
WORKDIR /app
COPY --from=build /app .

ENV ASPNETCORE_URLS=http://+:8080 \
    DOTNET_NOLOGO=1 \
    DOTNET_CLI_TELEMETRY_OPTOUT=1 \
    PIP_BREAK_SYSTEM_PACKAGES=1 \
    PIP_USER=1 \
    Executor__WorkRoot=/work \
    Executor__Tags__0=python \
    Executor__Tags__1=node \
    Executor__Tags__2=dotnet \
    Executor__Tags__3=bash \
    Executor__Tags__4=lua \
    Executor__Tags__5=ai

EXPOSE 8080
HEALTHCHECK --interval=30s --timeout=5s CMD curl -fsS http://localhost:8080/healthz || exit 1
ENTRYPOINT ["dotnet", "JobExecutor.dll"]
