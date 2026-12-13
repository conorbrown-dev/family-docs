# Builds the web page and the API into one small image.

FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci
COPY web/ ./
RUN npm run build -- --outDir /out/wwwroot

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY src/FamilyDocs.Api/FamilyDocs.Api.csproj src/FamilyDocs.Api/
RUN dotnet restore src/FamilyDocs.Api/FamilyDocs.Api.csproj
COPY src/ src/
RUN dotnet publish src/FamilyDocs.Api/FamilyDocs.Api.csproj -c Release -o /out --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=api /out ./
COPY --from=web /out/wwwroot ./wwwroot
ENV Urls=http://0.0.0.0:8080 \
    Storage__Root=/data
VOLUME /data
EXPOSE 8080
USER app
ENTRYPOINT ["dotnet", "FamilyDocs.Api.dll"]
