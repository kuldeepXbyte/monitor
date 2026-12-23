# Build context: repository root. Produces the agent downloads (same file names as scripts/publish-agent.ps1) and,
# when run, copies them into the /out volume.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
RUN apt-get update && apt-get install -y --no-install-recommends zip && rm -rf /var/lib/apt/lists/*
WORKDIR /src
COPY Backend/dSecure.Domain Backend/dSecure.Domain
COPY Agent/dSecure.Agent Agent/dSecure.Agent
RUN mkdir /packages \
 && dotnet publish Agent/dSecure.Agent -c Release -r linux-x64 --self-contained -p:DebugType=none -o /tmp/linux \
 && dotnet publish Agent/dSecure.Agent -c Release -r win-x64 --self-contained -p:DebugType=none -o /tmp/win \
 && tar -czf /packages/dsecure-agent-linux-x64.tar.gz -C /tmp/linux . \
 && (cd /tmp/win && zip -qr /packages/dsecure-agent-win-x64.zip .)

FROM alpine:3.21
COPY --from=build /packages /packages
CMD ["sh", "-c", "cp /packages/* /out/"]
