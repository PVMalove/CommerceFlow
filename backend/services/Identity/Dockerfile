# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для хостов Identity (API + Worker).
# Контекст сборки: директория `backend/`!
# Примеры сборки:
#   docker build -f services/Identity/Dockerfile --target api    -t productsflow/identity-api:dev backend/
#   docker build -f services/Identity/Dockerfile --target worker -t productsflow/identity-worker:dev backend/

# ==============================================================================
# Stage 1: Общий build-контекст с кэшированием NuGet restore
# ==============================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Копируем централизованные файлы сборки и .csproj первыми ради кэша слоёв Docker
COPY global.json Directory.Build.props Directory.Packages.props ./

COPY libs/ProductsFlow.Kernel.Domain/ProductsFlow.Kernel.Domain.csproj libs/ProductsFlow.Kernel.Domain/
COPY libs/ProductsFlow.Kernel.Platform/ProductsFlow.Kernel.Platform.csproj libs/ProductsFlow.Kernel.Platform/
COPY libs/ProductsFlow.Persistence.Postgres/ProductsFlow.Persistence.Postgres.csproj libs/ProductsFlow.Persistence.Postgres/
COPY libs/ProductsFlow.Messaging.RabbitMq/ProductsFlow.Messaging.RabbitMq.csproj libs/ProductsFlow.Messaging.RabbitMq/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/

COPY services/Identity/src/ProductsFlow.Identity.Domain/ProductsFlow.Identity.Domain.csproj services/Identity/src/ProductsFlow.Identity.Domain/
COPY services/Identity/src/ProductsFlow.Identity.Infrastructure/ProductsFlow.Identity.Infrastructure.csproj services/Identity/src/ProductsFlow.Identity.Infrastructure/
COPY services/Identity/src/ProductsFlow.Identity.Host.Api/ProductsFlow.Identity.Host.Api.csproj services/Identity/src/ProductsFlow.Identity.Host.Api/
COPY services/Identity/src/ProductsFlow.Identity.Host.Worker/ProductsFlow.Identity.Host.Worker.csproj services/Identity/src/ProductsFlow.Identity.Host.Worker/

RUN dotnet restore services/Identity/src/ProductsFlow.Identity.Host.Api/ProductsFlow.Identity.Host.Api.csproj \
 && dotnet restore services/Identity/src/ProductsFlow.Identity.Host.Worker/ProductsFlow.Identity.Host.Worker.csproj

# Копируем исходный код библиотек и сервиса Identity
COPY libs/ libs/
COPY services/Identity/src/ services/Identity/src/

# ==============================================================================
# Stage 2: Publish для каждого хоста
# ==============================================================================
FROM build AS publish-api
RUN dotnet publish services/Identity/src/ProductsFlow.Identity.Host.Api/ProductsFlow.Identity.Host.Api.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-worker
RUN dotnet publish services/Identity/src/ProductsFlow.Identity.Host.Worker/ProductsFlow.Identity.Host.Worker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ==============================================================================
# Stage 3: Финальные минимальные runtime-образы (non-root USER $APP_UID)
# ==============================================================================
FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=publish-api /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Identity.Host.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS worker
WORKDIR /app
COPY --from=publish-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Identity.Host.Worker.dll"]
