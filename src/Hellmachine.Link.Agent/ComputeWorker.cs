using System.Security.Cryptography;
using System.Text;
using Hellmachine.Link.Core.Computing;
using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Diagnostics;
using Hellmachine.Link.Core.Ipc;
using Hellmachine.Link.Core.Monitoring;
using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Hellmachine.Link.Integrations.Harness;

namespace Hellmachine.Link.Agent;

internal sealed class ComputeWorker(AgentRuntime runtime, JsonSettingsStore<MachineSettings> settings,
    MonitoringCache monitoring, DiagnosticLog log, IServiceProvider services, LocalMockHarness mock, DraftHarnessClient draft,
    TimeProvider time, JobJournal journal, WorkspacePresence workspaces, ComputeFiles files)
    : BackgroundService, IComputeRuntime
{
    private static readonly ComputeService[] DemoServices = Enum.GetValues<ComputeService>();
    private readonly IPresenceSource? presenceSource = services.GetService<IPresenceSource>();
    private readonly IHarnessCredentials? credentials = services.GetService<IHarnessCredentials>();
    private readonly HarnessSession connection = new(time, Random.Shared.NextDouble);
    private long credentialRevision;
    private HarnessMode previousMode;
    private Guid? node;
    private JobAnswer? lastAnswer;
    private Task<(ComputeConfiguration Configuration, Observation Value)>? pendingObservation;
    private ComputeStatus state = new(null, new(HarnessPhase.Disabled, null, null),
        new(ComputeDisposition.Unknown, PolicyReason.PresenceUnknown, [], 0, 0, 0, 0),
        PresenceState.Unknown, null, null, Capacity.Unknown, [], [], ComputeControl.Resume, false);

    public ComputeStatus Read() => Volatile.Read(ref state);

    public void ObserveWorkspace(WorkspaceChanged change, uint? sessionId)
    {
        if (runtime.Mode == AgentMode.Simulation) { sessionId = 1; }
        if (sessionId is { } id && workspaces.Observe(id, change)) { log.Write(DiagnosticEvent.WorkspaceChanged); }
    }

    public bool RequestDemo(ComputeConfiguration options, JobKind? kind, Guid? cancelJob)
    {
        var current = Read();
        if (options.Harness.Mode != HarnessMode.Mock || current.Mode != HarnessMode.Mock ||
            current.Connection.Phase != HarnessPhase.Online) { return false; }
        if (kind is { } demo) { return mock.Offer(demo); }
        return current.Jobs.FirstOrDefault(job => job.JobId == cancelJob) is { } job && mock.Cancel(job);
    }

    public async Task<bool> StoreCredentialAsync(HarnessConfiguration options, byte[] credential, CancellationToken token)
    {
        if (credentials is null || options.Mode is not (HarnessMode.Pending or HarnessMode.DraftTest) ||
            ComputeValidation.NormalizeBase(options.BaseUrl) is not { } address ||
            !await credentials.StoreAsync(address, credential, token).ConfigureAwait(false))
        {
            return false;
        }

        Interlocked.Increment(ref credentialRevision);
        return true;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        node = await LoadNodeAsync(stoppingToken).ConfigureAwait(false);
        await journal.InitializeAsync(stoppingToken).ConfigureAwait(false);
        while (!stoppingToken.IsCancellationRequested)
        {
            await TickAsync(stoppingToken).ConfigureAwait(false);
            await Task.Delay(TimeSpan.FromSeconds(1), time, stoppingToken).ConfigureAwait(false);
        }
    }

    private async Task TickAsync(CancellationToken token)
    {
        var machine = await settings.LoadAsync(token).ConfigureAwait(false);
        var config = machine.Value.Compute ?? ComputeConfiguration.Default;
        if (previousMode != config.Harness.Mode)
        {
            mock.Clear();
            lastAnswer = null;
            previousMode = config.Harness.Mode;
        }

        connection.Configure(config.Harness, Volatile.Read(ref credentialRevision));
        await journal.AdvanceAsync(token).ConfigureAwait(false);

        var synthetic = runtime.Mode == AgentMode.Simulation && config.Harness.Mode == HarnessMode.Mock;
        var observed = await ObserveAsync(config, synthetic, token).ConfigureAwait(false);
        var capacity = synthetic ? new Capacity(85, 90, 8192, 16384) : ComputePolicyEngine.FromHardware(monitoring.Read().Hardware);
        var policy = Decide(machine, config, observed, capacity, connection.Status.Phase == HarnessPhase.Online);
        Publish(config, observed, capacity, synthetic, policy);

        if (!connection.Due || node is not { } id) { return; }
        var isMock = config.Harness.Mode == HarnessMode.Mock;
        var endpoint = ComputeValidation.NormalizeBase(config.Harness.BaseUrl);
        var secret = !isMock && endpoint is not null && credentials is not null
            ? await credentials.ReadAsync(endpoint, token).ConfigureAwait(false) : null;
        try
        {
            var registration = new NodeRegistration(HarnessContract.Version, id, runtime.Version.Split('+', 2)[0], isMock,
                isMock ? DemoServices : [], capacity);
            var reply = await connection.TickAsync(isMock ? mock : draft, endpoint, secret ?? [], registration,
                enrollment => new NodeHeartbeat(HarnessContract.Version, id, enrollment, capacity, policy,
                    observed.Presence.State, isMock ? journal.Reports : [], lastAnswer), token).ConfigureAwait(false);

            if (reply is { Reconciled: true, Directive: { } command })
            {
                // A reply may be delayed while an operator changes availability. Re-read all local gates.
                machine = await settings.LoadAsync(token).ConfigureAwait(false);
                var latest = machine.Value.Compute ?? ComputeConfiguration.Default;
                if (isMock && latest.Harness.Mode == HarnessMode.Mock)
                {
                    config = latest;
                    observed = await ObserveAsync(config, synthetic, token).ConfigureAwait(false);
                    capacity = synthetic ? capacity : ComputePolicyEngine.FromHardware(monitoring.Read().Hardware);
                    policy = Decide(machine, config, observed, capacity, true);
                    await HandleCommandAsync(command, policy, capacity, token).ConfigureAwait(false);
                }
                else if (command.Offer is { } offer)
                {
                    lastAnswer = new(offer.JobId, offer.LeaseId, JobPhase.Rejected, JobReject.Unreconciled);
                }
            }

            policy = Decide(machine, config, observed, capacity, connection.Status.Phase == HarnessPhase.Online);
            Publish(config, observed, capacity, synthetic, policy);
        }
        finally
        {
            if (secret is not null) { CryptographicOperations.ZeroMemory(secret); }
        }
    }

    private async Task HandleCommandAsync(JobDirective command, ComputeDecision policy, Capacity capacity, CancellationToken token)
    {
        if (command is { Kind: DirectiveKind.Offer, Offer: { } offer, Cancel: null })
        {
            lastAnswer = await journal.OfferAsync(offer, true, policy, capacity, token).ConfigureAwait(false);
            log.Write(lastAnswer.Reason == JobReject.None ? DiagnosticEvent.ComputeJobAcknowledged : DiagnosticEvent.ComputeJobRejected);
        }
        else if (command is { Kind: DirectiveKind.Cancel, Offer: null, Cancel: { } cancel })
        {
            lastAnswer = await journal.CancelAsync(cancel, token).ConfigureAwait(false);
            log.Write(lastAnswer.Reason == JobReject.None ? DiagnosticEvent.ComputeJobCancellationRequested : DiagnosticEvent.ComputeJobRejected);
        }
        else
        {
            log.Write(DiagnosticEvent.ComputeJobRejected);
        }
    }

    private ComputeDecision Decide(SettingsResult<MachineSettings> machine, ComputeConfiguration config,
        Observation observation, Capacity capacity, bool reconciled)
    {
        var jobs = journal.Running;
        var decision = ComputePolicyEngine.Evaluate(config, new PolicyInputs(machine.CanSave && machine.Value.ComputePolicy.AllowNewJobs,
            observation.Presence, observation.Workspace?.WorkspaceId, observation.Workspace?.PolicyId,
            observation.PriorityProcess, capacity, reconciled && journal.Healthy, config.Harness.Mode == HarnessMode.Mock,
            jobs.Count), time.GetUtcNow());
        return decision.PermitsOffers && jobs.Any(job => !decision.AllowedClasses.Contains(job.Kind))
            ? decision with { Disposition = ComputeDisposition.Drain, Reason = PolicyReason.JobClassDenied }
            : decision;
    }

    private void Publish(ComputeConfiguration config, Observation observation, Capacity capacity, bool synthetic, ComputeDecision policy)
    {
        var status = node is null && config.Harness.Mode != HarnessMode.Disabled
            ? new HarnessStatus(HarnessPhase.ContractPending, null, null) : connection.Status;
        Volatile.Write(ref state, new ComputeStatus(node, status, policy, observation.Presence.State,
            observation.Presence.IdleSeconds, observation.Workspace?.WorkspaceId, capacity,
            config.Harness.Mode == HarnessMode.Mock ? DemoServices : [], journal.Reports, config.Control, synthetic, config.Harness.Mode));
    }

    private async Task<Observation> ObserveAsync(ComputeConfiguration config, bool synthetic, CancellationToken token)
    {
        if (synthetic)
        {
            return new(new(PresenceState.SignedIn, 1, 0, time.GetUtcNow()), workspaces.Read(1), false);
        }

        if (presenceSource is null) { return Observation.Unknown; }
        pendingObservation ??= Task.Run(() => Capture(config, presenceSource), CancellationToken.None);
        try
        {
            var observation = await pendingObservation.WaitAsync(TimeSpan.FromSeconds(1), time, token).ConfigureAwait(false);
            pendingObservation = null;
            return observation.Configuration == config ? observation.Value : Observation.Unknown;
        }
        catch (TimeoutException) { return Observation.Unknown; }
    }

    private (ComputeConfiguration Configuration, Observation Value) Capture(ComputeConfiguration config, IPresenceSource source)
    {
        try
        {
            var presence = source.Read();
            var workspace = workspaces.Read(presence.SessionId, presence.LogonAtUtc);
            var rule = config.Rules.FirstOrDefault(item => item.Id == (workspace?.PolicyId ?? workspace?.WorkspaceId));
            return (config, new(presence, workspace, source.HasPriorityProcess(presence.SessionId, rule?.PriorityProcesses ?? [])));
        }
        catch (Exception) { return (config, Observation.Unknown); }
    }

    private async Task<Guid?> LoadNodeAsync(CancellationToken token)
    {
        try
        {
            var bytes = await AtomicFile.ReadAsync(files.NodeId, 64, token).ConfigureAwait(false);
            return Guid.TryParseExact(Encoding.ASCII.GetString(bytes), "D", out var id) && id != Guid.Empty ? id : null;
        }
        catch (Exception exception) when (exception is FileNotFoundException or DirectoryNotFoundException)
        {
            var id = Guid.NewGuid();
            try
            {
                await AtomicFile.WriteAsync(files.NodeId, Encoding.ASCII.GetBytes(id.ToString("D")), token).ConfigureAwait(false);
                return id;
            }
            catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            return null;
        }
    }

    private sealed record Observation(Presence Presence, WorkspaceChanged? Workspace, bool? PriorityProcess)
    {
        public static Observation Unknown { get; } = new(Presence.Unknown, null, null);
    }
}

internal sealed record ComputeFiles(string NodeId);
