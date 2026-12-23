# Build context: repository root.  docker build -f Backend/dSecure.API/Dockerfile .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
# Restore first (cached unless a csproj changes)
COPY Backend/dSecure.Domain/dSecure.Domain.csproj Backend/dSecure.Domain/
COPY Backend/dSecure.Infrastructure/dSecure.Infrastructure.csproj Backend/dSecure.Infrastructure/
COPY Backend/dSecure.API/dSecure.API.csproj Backend/dSecure.API/
RUN dotnet restore Backend/dSecure.API/dSecure.API.csproj
COPY Backend/ Backend/
RUN dotnet publish Backend/dSecure.API/dSecure.API.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS final
WORKDIR /app
RUN apt-get update && apt-get install -y --no-install-recommends iputils-ping && rm -rf /var/lib/apt/lists/*
COPY --from=build /out .
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "dSecure.API.dll"]
