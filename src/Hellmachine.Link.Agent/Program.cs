using System.Diagnostics;
using System.Reflection;
using System.Runtime.Versioning;
using Hellmachine.Link.Agent;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Integrations;
using Hellmachine.Link.Integrations.Harness;
using Hellmachine.Link.Windows;
using Hellmachine.Link.Windows.Computing;
using Hellmachine.Link.Windows.Ipc;
using Hellmachine.Link.Windows.Monitoring;
using Hellmachine.Link.Windows.Security;
using Microsoft.Extensions.Hosting.WindowsServices;

var version = typeof(AgentWorker).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()!.InformationalVersion;

if (args is ["--version"])
{
    Console.WriteLine(version);
    return 0;
}

if (args is ["--health"] or ["--health", "--installed"])
{
    if (args.Length == 2 && !OperatingSystem.IsWindows())
    {
        return 2;
    }

    var endpoint = new LinkPipeEndpoint(args.Length == 2);
    var reply = await endpoint.CreateClient(TimeSpan.FromSeconds(3)).GetStateAsync(CancellationToken.None);
    if (reply is { Error: AgentError.None, State.Status: var status } &&
        (args.Length != 2 || status.Mode == AgentMode.WindowsService))
    {
        Console.WriteLine($"OK {status.Version} {status.Mode} {status.SettingsState}");
        return 0;
    }

    Console.Error.WriteLine($"Agent health: {reply.Error}");
    return 1;
}

var installed = OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService();
if (args.Length > 0 && (args is not ["--service"] || !installed))
{
    Console.Error.WriteLine("Hellmachine Link Agent: --version | --health [--installed]");
    return 2;
}

var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings { DisableDefaults = true });
if (OperatingSystem.IsWindows() && installed)
{
    ConfigureWindowsService(builder.Services);
}

builder.Logging.ClearProviders();
builder.Services.Configure<ConsoleLifetimeOptions>(options => options.SuppressStatusMessages = true);
builder.Services.Configure<HostOptions>(options => options.ShutdownTimeout = TimeSpan.FromSeconds(10));

var data = LinkPaths.AgentData(installed);
Action<DiagnosticEvent> sink = code => Console.WriteLine(code switch
{
    DiagnosticEvent.AgentStarted => "Agent im Konsolenmodus gestartet.",
    DiagnosticEvent.AgentStopped => "Agent beendet.",
    _ => code.ToString(),
});
if (OperatingSystem.IsWindows() && installed)
{
    sink = WriteWindowsEvent;
    builder.Services.AddSingleton<IHarnessCredentials>(new DpapiHarnessCredentials(
        new DpapiCredentialStore(Path.Combine(data, "Credentials"))));
    builder.Services.AddSingleton<IPresenceSource>(new WindowsPresence());
}

var log = new DiagnosticLog(Path.Combine(data, "Logs", "agent.jsonl"), sink);
builder.Services.AddSingleton(log);
builder.Services.AddSingleton(new MonitoringCache(TimeProvider.System));
if (OperatingSystem.IsWindows() && installed)
{
    builder.Services.AddSingleton(new HardwareCollector(new WindowsHardwareSensors(), TimeProvider.System, TimeSpan.FromSeconds(3)));
    builder.Services.AddSingleton(new NetworkCollector(WindowsNetwork.ReadAsync, TimeProvider.System));
    builder.Services.AddSingleton(new ResourceChecks(new LocalResourceProbe(), TimeProvider.System, TimeSpan.FromSeconds(2)));
    builder.Services.AddHostedService<MonitoringWorker>();
}
builder.Services.AddSingleton(LinkSettings.Machine(Path.Combine(data, "machine.json")));
builder.Services.AddSingleton(new LinkPipeEndpoint(installed));
builder.Services.AddSingleton(new AgentRuntime(version, installed ? AgentMode.WindowsService : AgentMode.Simulation));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton(new ComputeFiles(Path.Combine(data, "node-id.txt")));
builder.Services.AddSingleton<WorkspacePresence>();
builder.Services.AddSingleton<LocalMockHarness>();
builder.Services.AddSingleton(_ => DraftHarnessClient.CreateHttpClient());
builder.Services.AddSingleton<DraftHarnessClient>();
builder.Services.AddSingleton(provider => new JobJournal(Path.Combine(data, "mock-jobs.json"),
    provider.GetRequiredService<TimeProvider>(), new MockJobAdapter()));
builder.Services.AddSingleton<ComputeWorker>();
builder.Services.AddSingleton<IComputeRuntime>(provider => provider.GetRequiredService<ComputeWorker>());
builder.Services.AddHostedService(provider => provider.GetRequiredService<ComputeWorker>());
builder.Services.AddSingleton<IWindowsSessionProbe, SimulatedWindowsSessionProbe>();
builder.Services.AddSingleton<INetworkProbe, SimulatedNetworkProbe>();
builder.Services.AddSingleton<LocalStatusReader>();
builder.Services.AddHostedService<AgentWorker>();

try
{
    await builder.Build().RunAsync();
    return Environment.ExitCode;
}
catch (Exception)
{
    log.Write(DiagnosticEvent.AgentFailed);
    return 1;
}

[SupportedOSPlatform("windows")]
static void ConfigureWindowsService(IServiceCollection services) =>
    services.AddWindowsService(options => options.ServiceName = LinkPaths.ServiceName);

static void WriteWindowsEvent(DiagnosticEvent code)
{
    if (!OperatingSystem.IsWindows())
    {
        return;
    }

    try
    {
        var type = code switch
        {
            DiagnosticEvent.AgentFailed => EventLogEntryType.Error,
            DiagnosticEvent.SettingsInvalid or DiagnosticEvent.SettingsSaveFailed or DiagnosticEvent.RequestRejected or
                DiagnosticEvent.ComputeJobRejected =>
                EventLogEntryType.Warning,
            _ => EventLogEntryType.Information,
        };
        EventLog.WriteEntry("Hellmachine.Link.Agent", code.ToString(), type, (int)code);
    }
    catch (Exception exception) when (exception is InvalidOperationException or UnauthorizedAccessException or
        System.Security.SecurityException or System.ComponentModel.Win32Exception)
    {
        // The rolling file log is the fallback if the event source is unavailable.
    }
}
