# Build context: the repository root.
FROM mcr.microsoft.com/dotnet/sdk:10.0-alpine AS build
WORKDIR /repo
# Project files first, so packages are only restored again when a project file changes.
COPY Directory.Build.props ./
COPY src/OmniGate.Domain/*.csproj src/OmniGate.Domain/
COPY src/OmniGate.Application/*.csproj src/OmniGate.Application/
COPY src/OmniGate.Infrastructure/*.csproj src/OmniGate.Infrastructure/
COPY src/OmniGate.Api/*.csproj src/OmniGate.Api/
RUN dotnet restore src/OmniGate.Api
COPY src src
RUN dotnet publish src/OmniGate.Api --configuration Release --no-restore --output /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
# Commands: none (serve), `migrate` (update the database), `seed` (mock model and a client key).
ENTRYPOINT ["dotnet", "OmniGate.Api.dll"]
