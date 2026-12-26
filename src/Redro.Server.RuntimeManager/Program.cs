using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Redro.Server.RuntimeManager;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

builder.Services.AddWindowsService(options =>
{
    options.ServiceName = "REDRO Server Runtime Manager";
});

builder.Services.Configure<RuntimeManagerOptions>(
    builder.Configuration.GetSection(RuntimeManagerOptions.SectionName));
builder.Services.AddSingleton<WslRuntimeManager>();
builder.Services.AddHostedService<RuntimeManagerWorker>();

await builder.Build().RunAsync();
