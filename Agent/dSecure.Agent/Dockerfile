# Build from the repository root:  docker build -f Agent/dSecure.Agent/Dockerfile -t dsecure-agent .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/dSecure.Domain Backend/dSecure.Domain
COPY Agent/dSecure.Agent Agent/dSecure.Agent
RUN dotnet publish Agent/dSecure.Agent -c Release -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /out .
USER app
ENTRYPOINT ["dotnet", "dSecure.Agent.dll"]
