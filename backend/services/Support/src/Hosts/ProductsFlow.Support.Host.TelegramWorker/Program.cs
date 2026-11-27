using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using ProductsFlow.Support.Host.TelegramWorker;

var builder = Host.CreateApplicationBuilder(args);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(20));
builder.Services.AddSupportTelegramWorker(builder.Configuration);

using var host = builder.Build();
await host.RunAsync();
