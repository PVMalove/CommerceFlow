using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Application.Decorators;
using ProductsFlow.Order.Host.SagaWorker;
using ProductsFlow.Order.Messaging.Kafka;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(25));

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-saga-worker",
    activitySourceNames:
    [
        "ProductsFlow.Order.Sagas",
        OrderKafkaDiagnostics.SourceName
    ],
    meterNames:
    [
        OrderApplicationMetrics.MeterName,
        OrderKafkaDiagnostics.SourceName
    ]);

builder.Services.AddOrderSagaWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
