# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для Storefront API (ProductsFlow.Storefront.Host.Api: /api/web/v1 и /api/ios/v1).
# Контекст сборки: директория `backend/`!
# Пример сборки:
#   docker build -f services/Storefront/Dockerfile --target api -t productsflow/storefront-api:dev backend/

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./

COPY libs/ProductsFlow.Contracts.Grpc/ProductsFlow.Contracts.Grpc.csproj libs/ProductsFlow.Contracts.Grpc/
COPY libs/ProductsFlow.Kernel.Domain/ProductsFlow.Kernel.Domain.csproj libs/ProductsFlow.Kernel.Domain/
COPY libs/ProductsFlow.Kernel.Platform/ProductsFlow.Kernel.Platform.csproj libs/ProductsFlow.Kernel.Platform/
COPY libs/ProductsFlow.Order.Contracts/ProductsFlow.Order.Contracts.csproj libs/ProductsFlow.Order.Contracts/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/

COPY services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/ProductsFlow.Catalog.Contracts.csproj services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/
COPY services/Identity/src/Core/ProductsFlow.Identity.Contracts/ProductsFlow.Identity.Contracts.csproj services/Identity/src/Core/ProductsFlow.Identity.Contracts/

COPY services/Storefront/src/Core/ProductsFlow.Storefront.Application/ProductsFlow.Storefront.Application.csproj services/Storefront/src/Core/ProductsFlow.Storefront.Application/
COPY services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/ProductsFlow.Storefront.Infrastructure.csproj services/Storefront/src/Infrastructure/ProductsFlow.Storefront.Infrastructure/
COPY services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/ProductsFlow.Storefront.Host.Api.csproj services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/

RUN dotnet restore services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/ProductsFlow.Storefront.Host.Api.csproj

COPY libs/ libs/
COPY services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/ services/Catalog/src/Core/ProductsFlow.Catalog.Contracts/
COPY services/Identity/src/Core/ProductsFlow.Identity.Contracts/ services/Identity/src/Core/ProductsFlow.Identity.Contracts/
COPY services/Storefront/src/ services/Storefront/src/

FROM build AS publish-api
RUN dotnet publish services/Storefront/src/Hosts/ProductsFlow.Storefront.Host.Api/ProductsFlow.Storefront.Host.Api.csproj \
    -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app

ENV ASPNETCORE_ENVIRONMENT=Production \
    DOTNET_EnableDiagnostics=0 \
    DOTNET_gcServer=1 \
    DOTNET_GCDynamicAdaptationMode=1 \
    DOTNET_GCHeapHardLimitPercent=0x4B \
    BffApi__HttpPort=8080

COPY --from=publish-api /app/publish .
USER $APP_UID
EXPOSE 8080
ENTRYPOINT ["dotnet", "ProductsFlow.Storefront.Host.Api.dll"]
