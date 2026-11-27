# syntax=docker/dockerfile:1.7
# Multi-stage Dockerfile для всех 5 хостов Support (API + Migrator + TicketWorker + VoiceWorker + TelegramWorker).
# Контекст сборки: директория `backend/`!
# Примеры сборки:
#   docker build -f services/Support/Dockerfile --target api             -t productsflow/support-api:dev backend/
#   docker build -f services/Support/Dockerfile --target migrator        -t productsflow/support-migrator:dev backend/
#   docker build -f services/Support/Dockerfile --target ticket-worker   -t productsflow/support-ticket-worker:dev backend/
#   docker build -f services/Support/Dockerfile --target voice-worker    -t productsflow/support-voice-worker:dev backend/
#   docker build -f services/Support/Dockerfile --target telegram-worker -t productsflow/support-telegram-worker:dev backend/

FROM mcr.microsoft.com/dotnet/sdk:10.0 AS build
WORKDIR /src

COPY global.json Directory.Build.props Directory.Packages.props ./

COPY libs/ProductsFlow.Kernel.Domain/ProductsFlow.Kernel.Domain.csproj libs/ProductsFlow.Kernel.Domain/
COPY libs/ProductsFlow.Kernel.Platform/ProductsFlow.Kernel.Platform.csproj libs/ProductsFlow.Kernel.Platform/
COPY libs/ProductsFlow.Messaging.RabbitMq/ProductsFlow.Messaging.RabbitMq.csproj libs/ProductsFlow.Messaging.RabbitMq/
COPY libs/ProductsFlow.Persistence.Postgres/ProductsFlow.Persistence.Postgres.csproj libs/ProductsFlow.Persistence.Postgres/
COPY libs/ProductsFlow.Security.Identity/ProductsFlow.Security.Identity.csproj libs/ProductsFlow.Security.Identity/
COPY libs/ProductsFlow.Observability.Core/ProductsFlow.Observability.Core.csproj libs/ProductsFlow.Observability.Core/
COPY libs/ProductsFlow.Observability/ProductsFlow.Observability.csproj libs/ProductsFlow.Observability/

COPY services/Support/src/Core/ProductsFlow.Support.Domain/ProductsFlow.Support.Domain.csproj services/Support/src/Core/ProductsFlow.Support.Domain/
COPY services/Support/src/Core/ProductsFlow.Support.Application/ProductsFlow.Support.Application.csproj services/Support/src/Core/ProductsFlow.Support.Application/

COPY services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/ProductsFlow.Support.Persistence.Postgres.csproj services/Support/src/Infrastructure/ProductsFlow.Support.Persistence.Postgres/
COPY services/Support/src/Infrastructure/ProductsFlow.Support.Storage.Audio/ProductsFlow.Support.Storage.Audio.csproj services/Support/src/Infrastructure/ProductsFlow.Support.Storage.Audio/
COPY services/Support/src/Infrastructure/ProductsFlow.Support.Realtime.Redis/ProductsFlow.Support.Realtime.Redis.csproj services/Support/src/Infrastructure/ProductsFlow.Support.Realtime.Redis/
COPY services/Support/src/Infrastructure/ProductsFlow.Support.Telegram/ProductsFlow.Support.Telegram.csproj services/Support/src/Infrastructure/ProductsFlow.Support.Telegram/
COPY services/Support/src/Infrastructure/ProductsFlow.Support.IdentityClient/ProductsFlow.Support.IdentityClient.csproj services/Support/src/Infrastructure/ProductsFlow.Support.IdentityClient/
COPY services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/ProductsFlow.Support.Infrastructure.csproj services/Support/src/Infrastructure/ProductsFlow.Support.Infrastructure/

COPY services/Support/src/Hosts/ProductsFlow.Support.Host.Api/ProductsFlow.Support.Host.Api.csproj services/Support/src/Hosts/ProductsFlow.Support.Host.Api/
COPY services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator/ProductsFlow.Support.Host.Migrator.csproj services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator/
COPY services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/ProductsFlow.Support.Host.TicketWorker.csproj services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/
COPY services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/ProductsFlow.Support.Host.VoiceWorker.csproj services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/
COPY services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/ProductsFlow.Support.Host.TelegramWorker.csproj services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/

RUN dotnet restore services/Support/src/Hosts/ProductsFlow.Support.Host.Api/ProductsFlow.Support.Host.Api.csproj \
 && dotnet restore services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator/ProductsFlow.Support.Host.Migrator.csproj \
 && dotnet restore services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/ProductsFlow.Support.Host.TicketWorker.csproj \
 && dotnet restore services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/ProductsFlow.Support.Host.VoiceWorker.csproj \
 && dotnet restore services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/ProductsFlow.Support.Host.TelegramWorker.csproj

COPY libs/ libs/
COPY services/Support/src/Core/ services/Support/src/Core/
COPY services/Support/src/Infrastructure/ services/Support/src/Infrastructure/
COPY services/Support/src/Hosts/ services/Support/src/Hosts/

FROM build AS publish-api
RUN dotnet publish services/Support/src/Hosts/ProductsFlow.Support.Host.Api/ProductsFlow.Support.Host.Api.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-migrator
RUN dotnet publish services/Support/src/Hosts/ProductsFlow.Support.Host.Migrator/ProductsFlow.Support.Host.Migrator.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-ticket-worker
RUN dotnet publish services/Support/src/Hosts/ProductsFlow.Support.Host.TicketWorker/ProductsFlow.Support.Host.TicketWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-voice-worker
RUN dotnet publish services/Support/src/Hosts/ProductsFlow.Support.Host.VoiceWorker/ProductsFlow.Support.Host.VoiceWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM build AS publish-telegram-worker
RUN dotnet publish services/Support/src/Hosts/ProductsFlow.Support.Host.TelegramWorker/ProductsFlow.Support.Host.TelegramWorker.csproj -c Release --no-restore -o /app/publish /p:UseAppHost=false

FROM mcr.microsoft.com/dotnet/aspnet:10.0 AS api
WORKDIR /app
COPY --from=publish-api /app/publish .
ENV ASPNETCORE_HTTP_PORTS=8080
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
EXPOSE 8080
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Host.Api.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS migrator
WORKDIR /app
COPY --from=publish-migrator /app/publish .
ENV DOTNET_gcServer=0
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Host.Migrator.dll"]
CMD ["--migrate", "--prepare-audio"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS ticket-worker
WORKDIR /app
COPY --from=publish-ticket-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Host.TicketWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS voice-worker
WORKDIR /app
COPY --from=publish-voice-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Host.VoiceWorker.dll"]

FROM mcr.microsoft.com/dotnet/runtime:10.0 AS telegram-worker
WORKDIR /app
COPY --from=publish-telegram-worker /app/publish .
ENV DOTNET_gcServer=1
ENV DOTNET_GCDynamicAdaptationMode=1
ENV DOTNET_GCHeapHardLimitPercent=0x4B
USER $APP_UID
ENTRYPOINT ["dotnet", "ProductsFlow.Support.Host.TelegramWorker.dll"]
