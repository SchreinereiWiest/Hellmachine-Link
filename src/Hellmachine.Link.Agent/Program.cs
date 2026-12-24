using Hellmachine.Link.Agent;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Integrations;
using Hellmachine.Link.Windows;

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    DisableDefaults = true,
});

builder.Logging.AddSimpleConsole();
builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
builder.Services.AddSingleton<IWindowsSessionProbe, SimulatedWindowsSessionProbe>();
builder.Services.AddSingleton<INetworkProbe, SimulatedNetworkProbe>();
builder.Services.AddSingleton<LocalStatusReader>();
builder.Services.AddHostedService<AgentWorker>();

await builder.Build().RunAsync();
