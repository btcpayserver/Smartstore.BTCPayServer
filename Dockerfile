# Builds Smartstore (pinned release) with the BTCPayServer payment module
# preinstalled. The module source from this repository is compiled against a
# pinned Smartstore release inside the core source tree, then the whole
# Smartstore.Web app is published with the module output in Modules/.
ARG SMARTSTORE_VERSION=6.4.0

# Fetch the Smartstore source tree the module builds against
FROM alpine/git AS smartstore-src
ARG SMARTSTORE_VERSION
WORKDIR /sm
RUN git clone --depth 1 --branch "${SMARTSTORE_VERSION}" https://github.com/smartstore/Smartstore.git .

# Build the full solution (core + bundled modules + this module)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG SMARTSTORE_VERSION
# Smartstore 6.x ships its ModuleBuilder packager prebuilt for .NET 9;
# roll forward onto the container's .NET 10 runtime
ENV DOTNET_ROLL_FORWARD=Major
WORKDIR /app
COPY --from=smartstore-src /sm/ .
COPY src/Smartstore.Modules/Smartstore.BTCPayServer/ ./src/Smartstore.Modules/Smartstore.BTCPayServer/
# Smartstore 6.4.0 ships an HTML comment inside the <columns> tag helper of
# _Grid.Topics.cshtml; .NET 10 SDK patches newer than the 6.4.0 release
# reject that (RZ2009) - strip the comment for the build
RUN sed -i 's|<!-- Invisible columns -->||g' src/Smartstore.Web/Areas/Admin/Views/Topic/_Grid.Topics.cshtml
RUN dotnet sln Smartstore.sln add src/Smartstore.Modules/Smartstore.BTCPayServer/Smartstore.BTCPayServer.csproj
RUN dotnet build Smartstore.sln -c Release

# Publish Smartstore.Web; the Modules/** include in Smartstore.Web.csproj
# ships the module output in Modules/Smartstore.BTCPayServer
WORKDIR /app/src/Smartstore.Web
RUN dotnet publish Smartstore.Web.csproj -c Release -o /app/release/publish \
    --no-self-contained \
    --no-restore

# Runtime image (mirrors the upstream Smartstore Dockerfile for 6.4.x)
FROM mcr.microsoft.com/dotnet/aspnet:10.0
EXPOSE 80
ENV ASPNETCORE_URLS="http://+:80"
WORKDIR /app
COPY --from=build /app/release/publish .

# Install wkhtmltopdf (script ships with the Smartstore source).
# The script mixes a bookworm repo into the trixie image and apt 404s
# intermittently; retry and degrade gracefully (PDF export only)
COPY --from=smartstore-src /sm/install-wkhtmltopdf.sh /tmp/
RUN chmod +x /tmp/install-wkhtmltopdf.sh \
    && for i in 1 2 3; do /tmp/install-wkhtmltopdf.sh && break || sleep 5; done \
    || echo "WARNING: wkhtmltopdf installation failed - PDF export degraded" \
    && rm -f /tmp/install-wkhtmltopdf.sh

ENTRYPOINT ["./Smartstore.Web", "--urls", "http://0.0.0.0:80"]
