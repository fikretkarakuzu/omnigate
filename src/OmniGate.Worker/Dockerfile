# Build context: the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /repo
# Project files first, so packages are only restored again when a project file changes.
COPY Directory.Build.props ./
COPY src/OmniGate.Domain/*.csproj src/OmniGate.Domain/
COPY src/OmniGate.Application/*.csproj src/OmniGate.Application/
COPY src/OmniGate.Infrastructure/*.csproj src/OmniGate.Infrastructure/
COPY src/OmniGate.Worker/*.csproj src/OmniGate.Worker/
RUN dotnet restore src/OmniGate.Worker
COPY src src
RUN dotnet publish src/OmniGate.Worker --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/runtime:10.0-alpine
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
ENTRYPOINT ["dotnet", "OmniGate.Worker.dll"]
