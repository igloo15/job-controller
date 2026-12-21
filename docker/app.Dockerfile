# Builds the sample ASP.NET host (which references the JobController library) and runs it with the script runtimes
# that Python and TypeScript tasks need. Build context: the repository root.

# ---- build ----
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore first, in its own layer, so dependency downloads are cached.
COPY .editorconfig Directory.Build.props Directory.Packages.props global.json README.md ./
COPY src/JobController/JobController.csproj src/JobController/
COPY src/JobController.ScriptHost/JobController.ScriptHost.csproj src/JobController.ScriptHost/
COPY samples/JobController.Sample/JobController.Sample.csproj samples/JobController.Sample/
COPY docs/schemas/ docs/schemas/
RUN dotnet restore samples/JobController.Sample/JobController.Sample.csproj

COPY src/ src/
COPY samples/ samples/
COPY docs/ docs/
RUN dotnet publish samples/JobController.Sample/JobController.Sample.csproj -c Release -o /app --no-restore

# ---- Node.js (needs >= 22.18 so TypeScript type stripping is on by default) ----
FROM node:24-slim AS node

# ---- runtime ----
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
RUN apt-get update \
    && apt-get install -y --no-install-recommends python3 curl \
    && rm -rf /var/lib/apt/lists/*
COPY --from=node /usr/local/bin/node /usr/local/bin/node

WORKDIR /app
COPY --from=build /app .

# The git clone of the tasks repository lives here; mount a volume to keep it across restarts.
RUN mkdir /data && chown app:app /data
USER app

ENV ASPNETCORE_HTTP_PORTS=8080 \
    JobController__LocalPath=/data/clone \
    JobController__StatePath=/data/state
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobController.Sample.dll"]
