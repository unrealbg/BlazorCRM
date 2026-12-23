# syntax=docker/dockerfile:1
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
# The interface formats dates and amounts with en-US.
RUN apk add --no-cache icu-libs tzdata \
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

# Caddy as an ordinary user. The binary gives up its file capability, so the container can run without any.
FROM caddy:2.11.9-alpine@sha256:003a97808e781aa9f7e75cc2f43d34d461099031faf5e20faefb9f61126836f0 AS proxy
RUN setcap -r /usr/bin/caddy \
    && addgroup -g 10001 -S caddy && adduser -u 10001 -S -D -H -G caddy caddy \
    && chown -R caddy:caddy /data && chmod -R go-rwx /data
USER 10001:10001
