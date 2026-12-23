# syntax=docker/dockerfile:1@sha256:572cebbc2b15e6f84c077742952674889cb63cd5e9b80abdffcbe587b6f19183
# Build from the root of the repository; deploy/README.md has the commands.
# Images are pinned by digest: the same commit gives the same base. Update the digests to receive security fixes.

FROM mcr.microsoft.com/dotnet/sdk:10.0.405-noble@sha256:1c547a334138af68cb39bc40ac7cb312d805818994691ac7bd4548340947a0fa AS build
ENV DOTNET_CLI_TELEMETRY_OPTOUT=1 DOTNET_NOLOGO=1
WORKDIR /repo
COPY . .
# wwwroot/css/site.css is committed, so the image needs no Node.js.
RUN --mount=type=cache,id=blazorcrm-nuget,target=/root/.nuget/packages \
    dotnet publish src/Presentation/Crm.Web/Crm.Web.csproj -c Release -o /app -p:RunTailwind=false -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0-alpine@sha256:9dd98219c969bce690111b002347724bbcb903c4604ec3bd09b452ed640b816a AS app
# The base image can be older than the fixes of its packages. A minimum version stops the build if a fix is not available.
# icu-libs: the interface formats dates and amounts with en-US.
RUN apk upgrade --no-cache \
    && apk add --no-cache icu-libs tzdata 'busybox>=1.37.0-r35' 'ssl_client>=1.37.0-r35' \
    && install -d -o "$APP_UID" -g "$APP_UID" -m 0700 /data/attachments
ENV DOTNET_SYSTEM_GLOBALIZATION_INVARIANT=false \
    ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    Attachments__UploadsRootPath=/data/attachments
WORKDIR /app
COPY --from=build /app .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Crm.Web.dll"]

# The same Caddy version as the image below, built with fixed Go modules; README.md in this folder says when to stop.
# deploy/caddy/go.sum fixes the content of every module.
FROM golang:1.27.5-alpine@sha256:8a75a689dd0c842764e6df05ff6d8a06fd2c2824f3668352f747bef28e6b39fa AS caddy-build
ENV CGO_ENABLED=0 GOTOOLCHAIN=local GOFLAGS=-mod=readonly
WORKDIR /caddy
COPY deploy/caddy/ .
# The tags are those of the official build.
RUN --mount=type=cache,id=blazorcrm-go-mod,target=/go/pkg/mod --mount=type=cache,id=blazorcrm-go-build,target=/root/.cache/go-build \
    go mod verify && go build -trimpath -tags=nobadger,nomysql,nopgx -ldflags='-s -w' -o /out/caddy .

# Caddy as an ordinary user. The binary has no file capability, so the container can run without any.
FROM caddy:2.11.9-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0 AS proxy
COPY --from=caddy-build /out/caddy /usr/bin/caddy
RUN apk upgrade --no-cache \
    && apk add --no-cache 'busybox>=1.37.0-r35' 'ssl_client>=1.37.0-r35' 'libcrypto3>=3.5.10-r0' 'libssl3>=3.5.10-r0' \
    && addgroup -g 10001 -S caddy && adduser -u 10001 -S -D -H -G caddy caddy \
    && chown -R caddy:caddy /data && chmod -R go-rwx /data
USER 10001:10001

# The official PostgreSQL with the package fixes that its newest image lacks. PostgreSQL, musl and ICU stay as they are, so existing volumes fit.
# gosu only changes from root to another user, and it is built with an old Go. This image starts as postgres, so nothing calls it;
# started as root, the official entry point stops with "gosu: not found".
FROM postgres:17.12-alpine@sha256:84962f84a57fd2e6333de040999ad81cb6497e10bbf428579955fec06c5db325 AS postgres
RUN apk add --no-cache 'busybox>=1.38.0-r13' 'ssl_client>=1.38.0-r13' 'krb5-libs>=1.22.5-r0' \
    && rm /usr/local/bin/gosu
USER 70:70
