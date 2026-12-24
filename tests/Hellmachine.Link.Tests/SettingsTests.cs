using Hellmachine.Link.Core.Contracts;
using Hellmachine.Link.Core.Settings;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class SettingsTests
{
    [Fact]
    public async Task MissingFilesUseSeparateSafeDefaults()
    {
        using var directory = new TemporaryDirectory();
        var machine = await LinkSettings.Machine(directory.File("machine.json")).LoadAsync(CancellationToken.None);
        var user = await LinkSettings.User(directory.File("user.json")).LoadAsync(CancellationToken.None);

        Assert.Equal(SettingsState.Defaults, machine.State);
        Assert.False(machine.Value.ComputePolicy.AllowNewJobs);
        Assert.Equal(SettingsState.Defaults, user.State);
        Assert.False(user.Value.StartWithWindows);
        Assert.False(File.Exists(directory.File("machine.json")));
    }

    [Fact]
    public async Task MigratesLegacyDocumentsAndWritesCurrentVersionOnSave()
    {
        using var directory = new TemporaryDirectory();
        var machinePath = directory.File("machine.json");
        var userPath = directory.File("user.json");
        const string oldMachine = """{"schemaVersion":0,"allowNewJobs":true}""";
        await File.WriteAllTextAsync(machinePath, oldMachine);
        await File.WriteAllTextAsync(userPath, """{"schemaVersion":0,"startWithWindows":true}""");

        var machineStore = LinkSettings.Machine(machinePath);
        var userStore = LinkSettings.User(userPath);
        var machine = await machineStore.LoadAsync(CancellationToken.None);
        var user = await userStore.LoadAsync(CancellationToken.None);

        Assert.Equal(new SettingsResult<MachineSettings>(new(1, new(true)), SettingsState.Migrated), machine);
        Assert.Equal(new SettingsResult<UserSettings>(new(1, true, 5), SettingsState.Migrated), user);
        Assert.Equal(oldMachine, await File.ReadAllTextAsync(machinePath));
        Assert.True(await machineStore.TrySaveAsync(machine.Value, CancellationToken.None));
        Assert.True(await userStore.TrySaveAsync(user.Value, CancellationToken.None));
        Assert.Equal(SettingsState.Loaded, (await machineStore.LoadAsync(CancellationToken.None)).State);
        Assert.Equal(SettingsState.Loaded, (await userStore.LoadAsync(CancellationToken.None)).State);
    }

    [Theory]
    [InlineData("{", SettingsState.Invalid)]
    [InlineData("""{"schemaVersion":1,"computePolicy":null}""", SettingsState.Invalid)]
    [InlineData("""{"schemaVersion":1,"computePolicy":{}}""", SettingsState.Invalid)]
    [InlineData("""{"schemaVersion":2,"schemaVersion":1,"computePolicy":{"allowNewJobs":true}}""", SettingsState.Invalid)]
    [InlineData("""{"schemaVersion":1,"computePolicy":{"allowNewJobs":true},"token":"example-secret"}""", SettingsState.Invalid)]
    [InlineData("""{"schemaVersion":2,"newShape":true}""", SettingsState.UnsupportedVersion)]
    public async Task InvalidOrFutureFilesRemainIntact(string contents, SettingsState state)
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("machine.json");
        await File.WriteAllTextAsync(path, contents);
        var store = LinkSettings.Machine(path);

        var loaded = await store.LoadAsync(CancellationToken.None);

        Assert.Equal(new SettingsResult<MachineSettings>(MachineSettings.Defaults, state), loaded);
        Assert.False(await store.TrySaveAsync(new(1, new ComputePolicy(true)), CancellationToken.None));
        Assert.Equal(contents, await File.ReadAllTextAsync(path));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(61)]
    public async Task RejectsInvalidRefreshIntervals(int seconds)
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("user.json");
        var store = LinkSettings.User(path);

        Assert.False(await store.TrySaveAsync(new(1, true, seconds), CancellationToken.None));
        Assert.False(File.Exists(path));
    }

    [Fact]
    public async Task RejectsARefreshIntervalEncodedAsText()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("user.json");
        await File.WriteAllTextAsync(path, """{"schemaVersion":1,"startWithWindows":true,"refreshSeconds":"5"}""");

        var result = await LinkSettings.User(path).LoadAsync(CancellationToken.None);

        Assert.Equal(SettingsState.Invalid, result.State);
        Assert.Equal(UserSettings.Defaults, result.Value);
    }

    [Fact]
    public async Task AcceptsUtf8BomAndPreservesSavedDocumentOnCancelledWrite()
    {
        using var directory = new TemporaryDirectory();
        var path = directory.File("user.json");
        const string text = """{"schemaVersion":1,"startWithWindows":true,"refreshSeconds":5}""";
        await File.WriteAllTextAsync(path, text, new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));
        var store = LinkSettings.User(path);
        Assert.Equal(SettingsState.Loaded, (await store.LoadAsync(CancellationToken.None)).State);

        using var cancellation = new CancellationTokenSource();
        await cancellation.CancelAsync();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => AtomicFile.WriteAsync(path, "replacement"u8.ToArray(), cancellation.Token));
        Assert.Equal(text, await File.ReadAllTextAsync(path));
        Assert.Single(Directory.GetFiles(Path.GetDirectoryName(path)!));
    }
}
