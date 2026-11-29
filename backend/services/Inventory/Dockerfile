# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для всех 5 хостов Inventory (API + Migrator + SagaWorker + OutboxWorker + ReadModelWorker).
# Контекст сборки: директория `backend/`!
# Примеры сборки:
#   docker build -f services/Inventory/Dockerfile --target api              -t productsflow/inventory-api:dev backend/
#   docker build -f services/Inventory/Dockerfile --target migrator         -t productsflow/inventory-migrator:dev backend/
#   docker build -f services/Inventory/Dockerfile --target saga-worker      -t productsflow/inventory-saga-worker:dev backend/
#   docker build -f services/Inventory/Dockerfile --target outbox-worker    -t productsflow/inventory-outbox-worker:dev backend/
#   docker build -f services/Inventory/Dockerfile --target readmodel-worker -t productsflow/inventory-readmodel-worker:dev backend/

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./

COPY libs/ProductsFlow.Contracts.Grpc/ProductsFlow.Contracts.Grpc.csproj libs/ProductsFlow.Contracts.Grpc/
COPY libs/ProductsFlow.Kernel.Domain/ProductsFlow.Kernel.Domain.csproj libs/ProductsFlow.Kernel.Domain/
COPY libs/ProductsFlow.Kernel.Platform/ProductsFlow.Kernel.Platform.csproj libs/ProductsFlow.Kernel.Platform/
COPY libs/ProductsFlow.Messaging.Kafka/ProductsFlow.Messaging.Kafka.csproj libs/ProductsFlow.Messaging.Kafka/
COPY libs/ProductsFlow.Persistence.Postgres/ProductsFlow.Persistence.Postgres.csproj libs/ProductsFlow.Persistence.Postgres/
COPY libs/ProductsFlow.Order.Contracts/ProductsFlow.Order.Contracts.csproj libs/ProductsFlow.Order.Contracts/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/

COPY services/Inventory/src/Core/ProductsFlow.Inventory.Domain/ProductsFlow.Inventory.Domain.csproj services/Inventory/src/Core/ProductsFlow.Inventory.Domain/
COPY services/Inventory/src/Core/ProductsFlow.Inventory.Application/ProductsFlow.Inventory.Application.csproj services/Inventory/src/Core/ProductsFlow.Inventory.Application/

COPY services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Persistence.Postgres/ProductsFlow.Inventory.Persistence.Postgres.csproj services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Persistence.Postgres/
COPY services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/ProductsFlow.Inventory.ReadModel.MongoDb.csproj services/Inventory/src/Infrastructure/ProductsFlow.Inventory.ReadModel.MongoDb/
COPY services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Messaging.Kafka/ProductsFlow.Inventory.Messaging.Kafka.csproj services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Messaging.Kafka/
COPY services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/ProductsFlow.Inventory.Infrastructure.csproj services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Infrastructure/
COPY services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Sagas/ProductsFlow.Inventory.Sagas.csproj services/Inventory/src/Infrastructure/ProductsFlow.Inventory.Sagas/

COPY services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/ProductsFlow.Inventory.Host.Api.csproj services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/
COPY services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator/ProductsFlow.Inventory.Host.Migrator.csproj services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator/
COPY services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.SagaWorker/ProductsFlow.Inventory.Host.SagaWorker.csproj services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.SagaWorker/
COPY services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker/ProductsFlow.Inventory.Host.OutboxWorker.csproj services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker/
COPY services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.ReadModelWorker/ProductsFlow.Inventory.Host.ReadModelWorker.csproj services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.ReadModelWorker/

RUN dotnet restore services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/ProductsFlow.Inventory.Host.Api.csproj \
 && dotnet restore services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator/ProductsFlow.Inventory.Host.Migrator.csproj \
 && dotnet restore services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.SagaWorker/ProductsFlow.Inventory.Host.SagaWorker.csproj \
 && dotnet restore services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker/ProductsFlow.Inventory.Host.OutboxWorker.csproj \
 && dotnet restore services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.ReadModelWorker/ProductsFlow.Inventory.Host.ReadModelWorker.csproj

COPY libs/ libs/
COPY services/Inventory/src/ services/Inventory/src/

FROM build AS publish-api
RUN dotnet publish services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Api/ProductsFlow.Inventory.Host.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-migrator
RUN dotnet publish services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.Migrator/ProductsFlow.Inventory.Host.Migrator.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-saga-worker
RUN dotnet publish services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.SagaWorker/ProductsFlow.Inventory.Host.SagaWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-outbox-worker
RUN dotnet publish services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.OutboxWorker/ProductsFlow.Inventory.Host.OutboxWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-readmodel-worker
RUN dotnet publish services/Inventory/src/Hosts/ProductsFlow.Inventory.Host.ReadModelWorker/ProductsFlow.Inventory.Host.ReadModelWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=publish-api /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Inventory.Host.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS migrator
WORKDIR /app
COPY --from=publish-migrator /app/publish .
ENV DOTNET_gcServer=0
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Inventory.Host.Migrator.dll"]
CMD ["--migrate"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS saga-worker
WORKDIR /app
COPY --from=publish-saga-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Inventory.Host.SagaWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS outbox-worker
WORKDIR /app
COPY --from=publish-outbox-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Inventory.Host.OutboxWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS readmodel-worker
WORKDIR /app
COPY --from=publish-readmodel-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Inventory.Host.ReadModelWorker.dll"]
