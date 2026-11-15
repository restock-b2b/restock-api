# syntax=docker/dockerfile:1
# Restock API. Multi-stage: the SDK image builds, the much smaller ASP.NET image runs.

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Project files first: the restore layer is cached until a dependency changes.
COPY global.json Directory.Build.props Directory.Packages.props ./
COPY src/Restock.Domain/Restock.Domain.csproj src/Restock.Domain/
COPY src/Restock.Application/Restock.Application.csproj src/Restock.Application/
COPY src/Restock.Infrastructure/Restock.Infrastructure.csproj src/Restock.Infrastructure/
COPY src/Restock.Api/Restock.Api.csproj src/Restock.Api/
RUN dotnet restore src/Restock.Api/Restock.Api.csproj

COPY src/ src/
RUN dotnet publish src/Restock.Api/Restock.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS runtime
WORKDIR /app
COPY --from=build /app .
ENV ASPNETCORE_HTTP_PORTS=8080
EXPOSE 8080
# The .NET images ship a non-root "app" user; never run the API as root.
USER $APP_UID
ENTRYPOINT ["dotnet", "Restock.Api.dll"]
