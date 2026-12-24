using Hellmachine.Link.Core.Workspaces;
using Xunit;

namespace Hellmachine.Link.Tests;

public sealed class WindowManagerTests
{
    [Fact]
    public void CadSlicesShareBoundaryWithNoGapOnNegativeXMonitor()
    {
        WindowBounds work = new(-3441, 21, 3441, 1398);
        var left = WindowManager.Calculate(work, new("", 0, 25));
        var right = WindowManager.Calculate(work, new("", 25, 75));

        Assert.Equal(-3441, left.X);
        Assert.Equal(left.X + left.Width, right.X);
        Assert.Equal(0, right.X + right.Width);
        Assert.Equal(1398, right.Height);
    }

    [Theory]
    [InlineData(true, false, false, PlacementResult.NoWindow)]
    [InlineData(false, true, false, PlacementResult.Maximized)]
    [InlineData(false, false, true, PlacementResult.TooSmall)]
    [InlineData(false, false, false, PlacementResult.Applied)]
    public async Task OnlyMovesASuitableForegroundWindow(bool absent, bool maximized, bool large, PlacementResult expected)
    {
        var fake = new FakePlacement(absent, maximized, large);
        var manager = new WindowManager(fake, TimeProvider.System);

        Assert.Equal(expected, await manager.ArrangeAsync(new("", 0, 25), TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(expected == PlacementResult.Applied, fake.Moved);
    }

    private sealed class FakePlacement(bool absent, bool maximized, bool large) : IWindowPlacement
    {
        public bool Moved { get; private set; }
        public PlacementWindow? FindForeground() => absent ? null : new(1, 7);
        public WindowBounds? GetWorkArea(string monitorId) => new(0, 20, 2000, 1000);
        public bool IsMaximized(PlacementWindow window) => maximized;
        public WindowMinimum? GetMinimum(PlacementWindow window, WindowBounds workArea) => new(large ? 600 : 300, 300);
        public bool MoveIfForeground(PlacementWindow window, WindowBounds bounds) => Moved = true;
    }
}
