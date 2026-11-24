FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src
COPY libs/ProductsFlow.Kernel.Domain libs/ProductsFlow.Kernel.Domain
COPY libs/ProductsFlow.Security.Identity libs/ProductsFlow.Security.Identity
COPY libs/ProductsFlow.Observability libs/ProductsFlow.Observability
COPY libs/ProductsFlow.Kernel.Platform libs/ProductsFlow.Kernel.Platform
COPY libs/ProductsFlow.Messaging.RabbitMq libs/ProductsFlow.Messaging.RabbitMq
COPY libs/ProductsFlow.Persistence.Postgres libs/ProductsFlow.Persistence.Postgres
COPY services/Support/src/ProductsFlow.Support.Application services/Support/src/ProductsFlow.Support.Application
COPY services/Support/src/ProductsFlow.Support.Infrastructure services/Support/src/ProductsFlow.Support.Infrastructure
COPY services/Support/src/ProductsFlow.Support.Domain services/Support/src/ProductsFlow.Support.Domain
COPY services/Support/src/ProductsFlow.Support.Api services/Support/src/ProductsFlow.Support.Api
COPY services/Support/src/ProductsFlow.Support.Worker services/Support/src/ProductsFlow.Support.Worker
RUN dotnet publish services/Support/src/ProductsFlow.Support.Api -c Release -o /out \
    && dotnet publish services/Support/src/ProductsFlow.Support.Worker -c Release -o /worker

FROM mcr.microsoft.com/dotnet/aspnet:10.0
WORKDIR /app
COPY --from=build /out ./
COPY --from=build /worker /worker
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Api.dll"]
