# Build context: repository root.  docker build -f Backend/NexGuard.API/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first (cached unless a csproj changes)
COPY Backend/NexGuard.Domain/NexGuard.Domain.csproj Backend/NexGuard.Domain/
COPY Backend/NexGuard.Infrastructure/NexGuard.Infrastructure.csproj Backend/NexGuard.Infrastructure/
COPY Backend/NexGuard.API/NexGuard.API.csproj Backend/NexGuard.API/
RUN dotnet restore Backend/NexGuard.API/NexGuard.API.csproj
COPY Backend/ Backend/
RUN dotnet publish Backend/NexGuard.API/NexGuard.API.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "NexGuard.API.dll"]
