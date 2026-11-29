# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для всех 6 хостов Catalog (API + Migrator + 4 воркера: Owner, Outbox, Search, ReadModel).
# Контекст сборки: директория `backend/`!
# Примеры сборки:
#   docker build -f services/Catalog/Dockerfile --target api               -t productsflow/catalog-api:dev backend/
#   docker build -f services/Catalog/Dockerfile --target migrator          -t productsflow/catalog-migrator:dev backend/
#   docker build -f services/Catalog/Dockerfile --target owner-worker      -t productsflow/catalog-owner-worker:dev backend/
#   docker build -f services/Catalog/Dockerfile --target outbox-worker     -t productsflow/catalog-outbox-worker:dev backend/
#   docker build -f services/Catalog/Dockerfile --target search-worker     -t productsflow/catalog-search-worker:dev backend/
#   docker build -f services/Catalog/Dockerfile --target readmodel-worker  -t productsflow/catalog-readmodel-worker:dev backend/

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
COPY libs/ProductsFlow.Persistence.Postgres/ProductsFlow.Persistence.Postgres.csproj libs/ProductsFlow.Persistence.Postgres/
COPY libs/ProductsFlow.Persistence.SqlServer/ProductsFlow.Persistence.SqlServer.csproj libs/ProductsFlow.Persistence.SqlServer/
COPY libs/ProductsFlow.Messaging.RabbitMq/ProductsFlow.Messaging.RabbitMq.csproj libs/ProductsFlow.Messaging.RabbitMq/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/

COPY services/Catalog/src/Core/ProductsFlow.Catalog.Domain/ProductsFlow.Catalog.Domain.csproj services/Catalog/src/Core/ProductsFlow.Catalog.Domain/
COPY services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/ProductsFlow.Catalog.Contracts.csproj services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/
COPY services/Catalog/src/Core/ProductsFlow.Catalog.Application/ProductsFlow.Catalog.Application.csproj services/Catalog/src/Core/ProductsFlow.Catalog.Application/

COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/ProductsFlow.Catalog.IdentityClient.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.IdentityClient/
COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Persistence.SqlServer/ProductsFlow.Catalog.Persistence.SqlServer.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Persistence.SqlServer/
COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.ReadModel.Postgres/ProductsFlow.Catalog.ReadModel.Postgres.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.ReadModel.Postgres/
COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/ProductsFlow.Catalog.Search.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Search/
COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Storage/ProductsFlow.Catalog.Storage.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Storage/
COPY services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/ProductsFlow.Catalog.Infrastructure.csproj services/Catalog/src/Infrastructure/ProductsFlow.Catalog.Infrastructure/

COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/ProductsFlow.Catalog.Host.Api.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/
COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Migrator/ProductsFlow.Catalog.Host.Migrator.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Migrator/
COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OwnerWorker/ProductsFlow.Catalog.Host.OwnerWorker.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OwnerWorker/
COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/ProductsFlow.Catalog.Host.OutboxWorker.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/
COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.SearchWorker/ProductsFlow.Catalog.Host.SearchWorker.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.SearchWorker/
COPY services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.ReadModelWorker/ProductsFlow.Catalog.Host.ReadModelWorker.csproj services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.ReadModelWorker/

RUN dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/ProductsFlow.Catalog.Host.Api.csproj \
 && dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Migrator/ProductsFlow.Catalog.Host.Migrator.csproj \
 && dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OwnerWorker/ProductsFlow.Catalog.Host.OwnerWorker.csproj \
 && dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/ProductsFlow.Catalog.Host.OutboxWorker.csproj \
 && dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.SearchWorker/ProductsFlow.Catalog.Host.SearchWorker.csproj \
 && dotnet restore services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.ReadModelWorker/ProductsFlow.Catalog.Host.ReadModelWorker.csproj

# Копируем исходный код библиотек и сервиса Catalog
COPY libs/ libs/
COPY services/Catalog/src/ services/Catalog/src/

# ==============================================================================
# Stage 2: Publish для каждого хоста
# ==============================================================================
FROM build AS publish-api
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Api/ProductsFlow.Catalog.Host.Api.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-migrator
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.Migrator/ProductsFlow.Catalog.Host.Migrator.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-owner-worker
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OwnerWorker/ProductsFlow.Catalog.Host.OwnerWorker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-outbox-worker
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.OutboxWorker/ProductsFlow.Catalog.Host.OutboxWorker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-search-worker
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.SearchWorker/ProductsFlow.Catalog.Host.SearchWorker.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-readmodel-worker
RUN dotnet publish services/Catalog/src/Hosts/ProductsFlow.Catalog.Host.ReadModelWorker/ProductsFlow.Catalog.Host.ReadModelWorker.csproj \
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
EXPOSE 8080 8081
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS migrator
WORKDIR /app
COPY --from=publish-migrator /app/publish .
ENV DOTNET_gcServer=0
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.Migrator.dll"]
CMD ["--migrate"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS owner-worker
WORKDIR /app
COPY --from=publish-owner-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.OwnerWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS outbox-worker
WORKDIR /app
COPY --from=publish-outbox-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.OutboxWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS search-worker
WORKDIR /app
COPY --from=publish-search-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
EXPOSE 9100
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.SearchWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS readmodel-worker
WORKDIR /app
COPY --from=publish-readmodel-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
EXPOSE 9101
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Catalog.Host.ReadModelWorker.dll"]
