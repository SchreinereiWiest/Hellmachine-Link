using Hellmachine.Link.Core.Settings;
using Hellmachine.Link.Core.Workspaces;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class WorkspaceTests
{
    [Fact]
    public async Task PersistentGamingHideSurvivesRestartAndSuppressesEdgeReveal()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Workspaces(directory.File("workspaces.json"));
        var manager = new WorkspaceManager(store, await store.LoadAsync(CancellationToken.None));
        Assert.True(await manager.UpdateAsync(settings => settings with
        {
            ActiveId = "gaming",
            Workspaces = settings.Workspaces.Select(p => p.Id == "gaming" ? p with { Dock = p.Dock with { Hidden = true } } : p).ToArray(),
        }, CancellationToken.None));

        var restarted = new WorkspaceManager(store, await store.LoadAsync(CancellationToken.None));
        var dock = restarted.Active.Dock;
        Assert.True(dock.Hidden);
        Assert.Equal(DockTransition.Keep, DockVisibility.Evaluate(dock, false, true, false, TimeSpan.Zero));
        Assert.Equal(DockTransition.Show, DockVisibility.Evaluate(dock with { Hidden = false }, false, true, false, TimeSpan.Zero));
        Assert.Equal(DockTransition.Hide,
            DockVisibility.Evaluate(dock with { Hidden = false }, true, false, false, TimeSpan.FromSeconds(1)));
        Assert.Equal(DockTransition.Keep,
            DockVisibility.Evaluate(dock with { Hidden = false }, true, false, true, TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public async Task SwitchPersistsAndResetRestoresAllDefaults()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Workspaces(directory.File("workspaces.json"));
        var manager = new WorkspaceManager(store, await store.LoadAsync(CancellationToken.None));
        var changes = new List<string>();
        manager.WorkspaceChanged += (_, change) => changes.Add(change.WorkspaceId);

        Assert.Equal(["CAD", "Office", "Development", "Gaming"], manager.Settings.Workspaces.Select(p => p.Name));
        Assert.False(await manager.SelectAsync("missing", CancellationToken.None));
        Assert.True(await manager.SelectAsync("gaming", CancellationToken.None));
        Assert.Equal(["gaming"], changes);
        var restarted = new WorkspaceManager(store, await store.LoadAsync(CancellationToken.None));
        Assert.Equal("gaming", restarted.Active.Id);
        Assert.True(await restarted.UpdateAsync(_ => WorkspaceDefaults.Create(), CancellationToken.None));
        Assert.Equal("cad", (await store.LoadAsync(CancellationToken.None)).Value.ActiveId);
    }

    [Fact]
    public async Task InvalidTargetsRemainEditableButDuplicateProfileIdsCannotBeSaved()
    {
        using var directory = new TemporaryDirectory();
        var store = LinkSettings.Workspaces(directory.File("workspaces.json"));
        var settings = WorkspaceDefaults.Create();

        Assert.NotNull(WorkspaceValidation.TargetError(settings.Workspaces[0].Apps[0]));
        Assert.True(await store.TrySaveAsync(settings, CancellationToken.None));
        Assert.False(await store.TrySaveAsync(settings with { Workspaces = [settings.Workspaces[0], settings.Workspaces[0]] },
            CancellationToken.None));
        Assert.Equal(4, (await store.LoadAsync(CancellationToken.None)).Value.Workspaces.Count);
    }

    [Theory]
    [InlineData(AppKind.Https, "https://example.invalid/", true)]
    [InlineData(AppKind.Https, "https://user@example.invalid/", false)]
    [InlineData(AppKind.Https, "file:///C:/test.exe", false)]
    [InlineData(AppKind.Shortcut, @"C:\Example\Example.lnk", true)]
    [InlineData(AppKind.Executable, @"\\example.invalid\share\Example.exe", false)]
    [InlineData(AppKind.AppId, "Example.Sample_abc!App", true)]
    [InlineData(AppKind.AppId, "shell:AppsFolder\\Example.Sample", false)]
    public void ValidatesEachTargetType(AppKind kind, string target, bool valid)
    {
        var app = WorkspaceDefaults.App("sample", "Sample", "S", kind) with { Target = target };
        Assert.Equal(valid, WorkspaceValidation.TargetError(app) is null);
    }
}
