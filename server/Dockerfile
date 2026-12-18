# MilaCollect: site + API num único container (Render, plano gratuito).
# Build a partir da pasta server\:  docker build -t milacollect .
# A porta vem da variável PORT (o Render define); sem ela, 8080.

# ---------- build ----------
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Restore primeiro (camada em cache enquanto os .csproj não mudam).
COPY MilaCollect.Server.sln ./
COPY src/MilaCollect.Shared/MilaCollect.Shared.csproj src/MilaCollect.Shared/
COPY src/MilaCollect.Api/MilaCollect.Api.csproj src/MilaCollect.Api/
COPY src/MilaCollect.Web/MilaCollect.Web.csproj src/MilaCollect.Web/
# PublishReadyToRun também no restore: senão o pacote do compilador R2R não é baixado (erro NETSDK1094).
RUN dotnet restore src/MilaCollect.Web/MilaCollect.Web.csproj -r linux-x64 -p:PublishReadyToRun=true

COPY src/ src/
RUN dotnet publish src/MilaCollect.Web/MilaCollect.Web.csproj \
        -c Release -r linux-x64 --self-contained false --no-restore \
        -p:PublishReadyToRun=true -p:DebugType=none \
        -o /app

# ---------- runtime ----------
# Imagem "chiseled-extra": mínima, sem shell, roda como usuário sem privilégios (app, uid 1654) e traz ICU e fusos
# horários (pt-BR e America/Porto_Velho nas planilhas e no painel).
FROM mcr.microsoft.com/dotnet/aspnet:10.0-noble-chiseled-extra AS final
WORKDIR /app
COPY --from=build /app ./

ENV ASPNETCORE_ENVIRONMENT=Production \
    ASPNETCORE_HTTP_PORTS=8080 \
    DOTNET_gcServer=0 \
    DOTNET_GCConserveMemory=5 \
    DOTNET_GCHeapHardLimitPercent=0x46 \
    DOTNET_TieredCompilation=1

EXPOSE 8080
ENTRYPOINT ["dotnet", "MilaCollect.Web.dll"]
