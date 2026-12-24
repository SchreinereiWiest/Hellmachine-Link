using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;

namespace Hellmachine.Link.Agent;

internal sealed class MonitoringWorker(HardwareCollector hardware, NetworkCollector network, ResourceChecks resources, MonitoringCache cache,
    JsonSettingsStore<MachineSettings> settings) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            var current = await settings.LoadAsync(stoppingToken);
            var options = current.Value.Monitoring ?? MonitoringOptions.Defaults;
            var measured = hardware.PollAsync(stoppingToken);
            var interfaces = network.PollAsync(options, stoppingToken);
            var checks = resources.PollAsync(options.Targets ?? [], stoppingToken);
            await Task.WhenAll(measured, interfaces, checks);
            cache.Publish(await measured, options.IntervalSeconds, (await interfaces) with { Resources = await checks });
            await Task.Delay(TimeSpan.FromSeconds(options.IntervalSeconds), stoppingToken);
        }
    }
}
