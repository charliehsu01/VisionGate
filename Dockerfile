# 多階段建置：前端 → 後端 → 執行環境（Linux）
FROM node:22-alpine AS web
WORKDIR /src/web
COPY web/package*.json ./
RUN npm ci
COPY web/ ./
RUN npm run build

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY Directory.Build.props global.json VisionGate.slnx ./
COPY src/ src/
COPY --from=web /src/src/VisionGate.Api/wwwroot src/VisionGate.Api/wwwroot
RUN dotnet publish src/VisionGate.Api -c Release -o /app

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /app ./
ENV ASPNETCORE_URLS=http://+:8080 \
    VISIONGATE_DATA_DIR=/data
VOLUME ["/data"]
EXPOSE 8080
ENTRYPOINT ["dotnet", "VisionGate.Api.dll"]
