using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Host.OutboxWorker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-outbox-worker");

builder.Services.AddOrderOutboxWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
