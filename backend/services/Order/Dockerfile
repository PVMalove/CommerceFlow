# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для всех 4 хостов Order (API + Migrator + SagaWorker + OutboxWorker).
# Контекст сборки: директория `backend/`!
# Примеры сборки:
#   docker build -f services/Order/Dockerfile --target api           -t productsflow/order-api:dev backend/
#   docker build -f services/Order/Dockerfile --target migrator      -t productsflow/order-migrator:dev backend/
#   docker build -f services/Order/Dockerfile --target saga-worker   -t productsflow/order-saga-worker:dev backend/
#   docker build -f services/Order/Dockerfile --target outbox-worker -t productsflow/order-outbox-worker:dev backend/

# ==============================================================================
# Stage 1: Общий build-контекст с кэшированием NuGet restore
# ==============================================================================
FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

# Копируем централизованные файлы сборки и .csproj первыми ради кэша слоёв Docker
COPY global.json Directory.Build.props Directory.Packages.props ./

COPY libs/ProductsFlow.Contracts.Grpc/ProductsFlow.Contracts.Grpc.csproj libs/ProductsFlow.Contracts.Grpc/
COPY libs/ProductsFlow.Kernel.Domain/ProductsFlow.Kernel.Domain.csproj libs/ProductsFlow.Kernel.Domain/
COPY libs/ProductsFlow.Kernel.Platform/ProductsFlow.Kernel.Platform.csproj libs/ProductsFlow.Kernel.Platform/
COPY libs/ProductsFlow.Messaging.Kafka/ProductsFlow.Messaging.Kafka.csproj libs/ProductsFlow.Messaging.Kafka/
COPY libs/ProductsFlow.Persistence.Postgres/ProductsFlow.Persistence.Postgres.csproj libs/ProductsFlow.Persistence.Postgres/
COPY libs/ProductsFlow.Order.Contracts/ProductsFlow.Order.Contracts.csproj libs/ProductsFlow.Order.Contracts/
COPY services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/ProductsFlow.Catalog.Contracts.csproj services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/

COPY services/Order/src/Core/ProductsFlow.Order.Domain/ProductsFlow.Order.Domain.csproj services/Order/src/Core/ProductsFlow.Order.Domain/
COPY services/Order/src/Core/ProductsFlow.Order.Application/ProductsFlow.Order.Application.csproj services/Order/src/Core/ProductsFlow.Order.Application/

COPY services/Order/src/Infrastructure/ProductsFlow.Order.Persistence.Postgres/ProductsFlow.Order.Persistence.Postgres.csproj services/Order/src/Infrastructure/ProductsFlow.Order.Persistence.Postgres/
COPY services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/ProductsFlow.Order.CatalogClient.csproj services/Order/src/Infrastructure/ProductsFlow.Order.CatalogClient/
COPY services/Order/src/Infrastructure/ProductsFlow.Order.Messaging.Kafka/ProductsFlow.Order.Messaging.Kafka.csproj services/Order/src/Infrastructure/ProductsFlow.Order.Messaging.Kafka/
COPY services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/ProductsFlow.Order.Infrastructure.csproj services/Order/src/Infrastructure/ProductsFlow.Order.Infrastructure/
COPY services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/ProductsFlow.Order.Sagas.csproj services/Order/src/Infrastructure/ProductsFlow.Order.Sagas/

COPY services/Order/src/Hosts/ProductsFlow.Order.Host.Api/ProductsFlow.Order.Host.Api.csproj services/Order/src/Hosts/ProductsFlow.Order.Host.Api/
COPY services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/ProductsFlow.Order.Host.Migrator.csproj services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/
COPY services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker/ProductsFlow.Order.Host.SagaWorker.csproj services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker/
COPY services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker/ProductsFlow.Order.Host.OutboxWorker.csproj services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker/

RUN dotnet restore services/Order/src/Hosts/ProductsFlow.Order.Host.Api/ProductsFlow.Order.Host.Api.csproj \
 && dotnet restore services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/ProductsFlow.Order.Host.Migrator.csproj \
 && dotnet restore services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker/ProductsFlow.Order.Host.SagaWorker.csproj \
 && dotnet restore services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker/ProductsFlow.Order.Host.OutboxWorker.csproj

# Копируем исходный код библиотек, контрактов Catalog и сервиса Order
COPY libs/ libs/
COPY services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/ services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/
COPY services/Order/src/ services/Order/src/

# ==============================================================================
# Stage 2: Publish для каждого хоста
# ==============================================================================
FROM build AS publish-api
RUN dotnet publish services/Order/src/Hosts/ProductsFlow.Order.Host.Api/ProductsFlow.Order.Host.Api.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-migrator
RUN dotnet publish services/Order/src/Hosts/ProductsFlow.Order.Host.Migrator/ProductsFlow.Order.Host.Migrator.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-saga-worker
RUN dotnet publish services/Order/src/Hosts/ProductsFlow.Order.Host.SagaWorker/ProductsFlow.Order.Host.SagaWorker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-outbox-worker
RUN dotnet publish services/Order/src/Hosts/ProductsFlow.Order.Host.OutboxWorker/ProductsFlow.Order.Host.OutboxWorker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

# ==============================================================================
# Stage 3: Финальные минимальные runtime-образы (non-root USER $APP_UID)
# 0x4B = 75% в hex (формат переменных окружения CoreCLR DOTNET_GCHeap*)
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
ENTRYPOINT ["dotnet", "ProductsFlow.Order.Host.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS migrator
WORKDIR /app
COPY --from=publish-migrator /app/publish .
ENV DOTNET_gcServer=0
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Order.Host.Migrator.dll"]
CMD ["--migrate"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS saga-worker
WORKDIR /app
COPY --from=publish-saga-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Order.Host.SagaWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS outbox-worker
WORKDIR /app
COPY --from=publish-outbox-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Order.Host.OutboxWorker.dll"]
