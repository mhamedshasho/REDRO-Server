using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Redro.Server.Agent.Services;

HostApplicationBuilder builder = Host.CreateApplicationBuilder(args);

if (OperatingSystem.IsWindows())
{
    builder.Services.AddWindowsService(options =>
    {
        options.ServiceName = "REDRO Server Agent";
    });
}

builder.Services.AddSingleton<NodeIdentityService>();
builder.Services.AddSingleton<SystemHealthCollector>();
builder.Services.AddHostedService<AgentWorker>();

await builder.Build().RunAsync();
