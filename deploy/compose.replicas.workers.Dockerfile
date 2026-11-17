# syntax=docker/dockerfile:1
# =============================================================================
# The nine workers in ONE image, for deploy/compose.replicas.yml only (local two-replica runs). Not a deploy image:
# each worker ships from its own deploy/Dockerfile.<name>-worker. This file publishes the nine hosts from one restore
# and one build of the shared projects, so a local run needs one SDK build instead of nine (each real worker build costs
# about 1.2 GB of disk). Os.Worker runs from its real image in the compose file; compose.replicas.real-images.yml and
# .github/workflows/replicas-e2e.yml run all nine from their real images.
# The runtime stage matches the deploy Dockerfiles (aspnet 10 Alpine, icu-libs, tzdata for Logic and Scheduler,
# user app); compose picks the worker with working_dir and entrypoint.
# Build: docker build -f deploy/compose.replicas.workers.Dockerfile -t blocks-os-net-react-workers:replicas .
# =============================================================================

ARG DOTNET_PUBLISH_PLATFORM=linux/amd64

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS publish
WORKDIR /src

COPY server ./server

RUN set -e; \
    for w in Os.Worker Data.Worker Localization.Worker Monitor.Worker Logic.Worker Scheduler.Worker MailBoxSync.Worker \
             Lmt.ManagedService.Worker Lmt.ArchiveRestore.Worker; do \
      dotnet publish server/src/Hosts/Workers/$w/$w.csproj -c Release -o /app/$w --no-self-contained -p:DebugType=None; \
    done; \
    rm -rf /root/.nuget/packages /src/server

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine AS final

LABEL org.opencontainers.image.title="blocks-os-net-react-workers-replicas" \
    org.opencontainers.image.description="The nine blocks-os-net-react workers, for the local two-replica compose run only."

WORKDIR /app

ENV DOTNET_ENVIRONMENT=Production \
    DOTNET_RUNNING_IN_CONTAINER=true \
    DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false

RUN apk add --no-cache icu-libs tzdata

COPY --from=publish /app .
RUN chown -R app:app /app

USER app

HEALTHCHECK --interval=30s --timeout=5s --start-period=20s --retries=3 \
    CMD pgrep -x dotnet || exit 1
