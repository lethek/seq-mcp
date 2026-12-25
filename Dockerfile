# Build once on the runner's own platform: the output is portable IL, so it runs on every target platform.
FROM --platform=$BUILDPLATFORM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
WORKDIR /src

COPY src/SeqMcp/SeqMcp.fsproj src/SeqMcp/
RUN dotnet restore src/SeqMcp/SeqMcp.fsproj

COPY README.md ./
COPY src/SeqMcp/ src/SeqMcp/
RUN dotnet publish src/SeqMcp/SeqMcp.fsproj -c Release --no-restore -o /app \
    -p:Version=$VERSION -p:UseAppHost=false

# Chiseled: no shell or package manager. Probe /healthz from the orchestrator instead of a HEALTHCHECK.
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled
WORKDIR /app
COPY --from=build /app ./

ENV ASPNETCORE_URLS=http://+:5250
USER 65532:65532
EXPOSE 5250

# HTTP mode refuses to start without MCP_AUTH_TOKEN.
ENTRYPOINT ["dotnet", "SeqMcp.dll", "--http"]
