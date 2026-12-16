# The New Day server (REST, MCP, token service). Build context: the repository root.
#   docker build -f src/NewDay.Server/Dockerfile -t newday-server .
# `dotnet NewDay.Server.dll migrate` runs the deployment migrations as the owner role and exits.
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY Directory.Build.props Directory.Packages.props nuget.config ./
COPY src/ src/
# NewDay.Plugins embeds the deterministic WASI layer from sdk/ (#179, #797).
COPY sdk/wasi/deterministic_wasi.wasm sdk/wasi/
RUN dotnet publish src/NewDay.Server/NewDay.Server.csproj -c Release -o /app --no-self-contained -p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
ENV ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_NOLOGO=1
COPY --from=build /app .
# The licence and the third-party licence texts and notices (#658), next to the Roboto licence the publish put there.
COPY LICENSE THIRD-PARTY-NOTICES.md src/NewDay.Server/THIRD-PARTY-LICENSES.txt /app/licenses/
# Non-root: the image's "app" user.
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "NewDay.Server.dll"]
