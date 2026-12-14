# Build from the repository root:  docker build -f Agent/NexGuard.Agent/Dockerfile -t nexguard-agent .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Backend/NexGuard.Domain Backend/NexGuard.Domain
COPY Agent/NexGuard.Agent Agent/NexGuard.Agent
RUN dotnet publish Agent/NexGuard.Agent -c Release -o /out

FROM mcr.microsoft.com/dotnet/runtime:10.0
WORKDIR /app
COPY --from=build /out .
USER app
ENTRYPOINT ["dotnet", "NexGuard.Agent.dll"]
