# Stage 1: Build TypeScript 7 + Lit PWA frontend with pnpm
FROM node:24-alpine AS web-build
WORKDIR /web
RUN corepack enable && corepack prepare pnpm@12.15.0 --activate
COPY src/Signet.Web/package.json src/Signet.Web/pnpm-lock.yaml ./
RUN pnpm install --frozen-lockfile
COPY src/Signet.Web/ ./
RUN pnpm run build

# Stage 2: Build .NET 11 backend
FROM mcr.microsoft.com/dotnet/sdk:11.0 AS dotnet-build
WORKDIR /src
COPY Signet.sln ./
COPY src/Signet.Server/Signet.Server.csproj src/Signet.Server/
RUN dotnet restore src/Signet.Server/Signet.Server.csproj
COPY src/Signet.Server/ src/Signet.Server/
COPY --from=web-build /web/dist src/Signet.Server/wwwroot
RUN dotnet publish src/Signet.Server/Signet.Server.csproj -c Release -o /app/publish --no-restore

# Stage 3: Minimal .NET 11 runtime image
FROM mcr.microsoft.com/dotnet/aspnet:11.0 AS runtime
WORKDIR /app
RUN mkdir -p /data/eml /data/keys /data/backgrounds
COPY --from=dotnet-build /app/publish ./
ENV ASPNETCORE_URLS=http://0.0.0.0:8080
ENV Signet__DataDir=/data
EXPOSE 8080
VOLUME ["/data"]
ENTRYPOINT ["dotnet", "Signet.Server.dll"]
