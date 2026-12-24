# The sample controller host (references the JobController library). Build context: the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props Directory.Packages.props global.json .editorconfig README.md ./
COPY src/JobController.Contracts/ src/JobController.Contracts/
COPY src/JobController/ src/JobController/
COPY samples/JobController.Sample/ samples/JobController.Sample/
RUN dotnet publish samples/JobController.Sample/JobController.Sample.csproj -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
ENTRYPOINT ["dotnet", "JobController.Sample.dll"]
