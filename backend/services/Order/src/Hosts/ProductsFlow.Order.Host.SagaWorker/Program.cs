using Microsoft.Extensions.Hosting;
using ProductsFlow.Observability.Core;
using ProductsFlow.Order.Host.SagaWorker;

var builder = Host.CreateApplicationBuilder(args);

builder.Services.AddProductsFlowObservability(
    builder.Configuration,
    serviceName: "order-saga-worker");

builder.Services.AddOrderSagaWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
