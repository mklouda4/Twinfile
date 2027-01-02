# Sestavení z kořene repozitáře: docker build -f src/Twinfile.Web/Dockerfile -t twinfile-web .
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
ARG VERSION=0.0.0-dev
WORKDIR /src
COPY src/Twinfile.Core/ src/Twinfile.Core/
COPY src/Twinfile.Web/ src/Twinfile.Web/
RUN dotnet publish src/Twinfile.Web/Twinfile.Web.csproj -c Release -o /out /p:UseAppHost=false /p:Version=$VERSION

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out .
# /keys = svazek s klíči k přihlašovací cookie
RUN mkdir -p /keys && chown "$APP_UID" /keys
ENV ASPNETCORE_HTTP_PORTS=8080 DataProtection__KeysPath=/keys
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "Twinfile.Web.dll"]
