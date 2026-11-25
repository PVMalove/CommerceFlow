using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Host.OutboxWorker;
using ProductsFlow.Order.Messaging.Kafka;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-outbox-worker",
    activitySourceNames: [OrderKafkaDiagnostics.SourceName],
    meterNames: [OrderKafkaDiagnostics.SourceName]);

builder.Services.AddOrderOutboxWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
