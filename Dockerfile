# Build the React app and the API, then run both from one small ASP.NET image.
FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package.json web/package-lock.json ./
RUN npm ci --no-audit --no-fund
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS api
WORKDIR /src
COPY src/OrderAssistant.Api/OrderAssistant.Api.csproj src/OrderAssistant.Api/
RUN dotnet restore src/OrderAssistant.Api/OrderAssistant.Api.csproj
COPY src/ src/
COPY --from=web /src/src/OrderAssistant.Api/wwwroot src/OrderAssistant.Api/wwwroot
RUN dotnet publish src/OrderAssistant.Api/OrderAssistant.Api.csproj -c Release -o /app --no-restore

FROM mcr.microsoft.com/dotnet/aspnet:10.0
# Npgsql (the PostgreSQL driver) probes for Kerberos; without this library it logs an error on every connection.
RUN apt-get update && apt-get install -y --no-install-recommends libgssapi-krb5-2 && rm -rf /var/lib/apt/lists/*
WORKDIR /app
COPY --from=api /app ./
ENV ASPNETCORE_URLS=http://+:8080
EXPOSE 8080
USER app
# Pass the key at run time: docker run -e Claude__ApiKey=sk-ant-... -p 8080:8080 order-assistant
ENTRYPOINT ["dotnet", "OrderAssistant.Api.dll"]
