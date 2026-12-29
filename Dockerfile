# Antes de construir: scripts/Get-AzureIcons.ps1 (los iconos oficiales no están en el repositorio)
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /repo
COPY src/ArchSimulator.Core src/ArchSimulator.Core
COPY src/ArchSimulator.Ai src/ArchSimulator.Ai
COPY src/ArchSimulator.Shared src/ArchSimulator.Shared
COPY src/ArchSimulator.Web.Client src/ArchSimulator.Web.Client
COPY src/ArchSimulator.Web src/ArchSimulator.Web
COPY rules rules
RUN dotnet publish src/ArchSimulator.Web -c Release -o /out

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
USER $APP_UID
ENTRYPOINT ["dotnet", "ArchSimulator.Web.dll"]
