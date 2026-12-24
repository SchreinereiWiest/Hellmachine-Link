namespace Hellmachine.Link.Core.Workspaces;

public readonly record struct WindowBounds(int X, int Y, int Width, int Height);
public readonly record struct PlacementWindow(nint Handle, int ProcessId);
public readonly record struct WindowMinimum(int Width, int Height);

public enum PlacementResult { Applied, NoWindow, Maximized, TooSmall, Unavailable }

public interface IWindowPlacement
{
    PlacementWindow? FindForeground();
    WindowBounds? GetWorkArea(string monitorId);
    bool IsMaximized(PlacementWindow window);
    WindowMinimum? GetMinimum(PlacementWindow window, WindowBounds workArea);
    bool MoveIfForeground(PlacementWindow window, WindowBounds bounds);
}

public sealed class WindowManager(IWindowPlacement platform, TimeProvider time)
{
    public async Task<PlacementResult> ArrangeAsync(MonitorRule rule, TimeSpan wait, CancellationToken token)
    {
        var started = time.GetTimestamp();
        do
        {
            token.ThrowIfCancellationRequested();
            if (platform.FindForeground() is { } window)
            {
                return Arrange(window, rule);
            }

            var remaining = wait - time.GetElapsedTime(started);
            if (remaining <= TimeSpan.Zero) { break; }
            await Task.Delay(TimeSpan.FromMilliseconds(Math.Min(remaining.TotalMilliseconds, 140)), time, token)
                .ConfigureAwait(false);
        }
        while (true);

        return PlacementResult.NoWindow;
    }

    private PlacementResult Arrange(PlacementWindow window, MonitorRule rule)
    {
        if (platform.IsMaximized(window))
        {
            return PlacementResult.Maximized;
        }

        if (platform.GetWorkArea(rule.MonitorId) is not { Width: > 0, Height: > 0 } area ||
            platform.GetMinimum(window, area) is not { } minimum)
        {
            return PlacementResult.Unavailable;
        }

        var bounds = Calculate(area, rule);
        if (bounds.Width < minimum.Width || bounds.Height < minimum.Height)
        {
            return PlacementResult.TooSmall;
        }

        return platform.MoveIfForeground(window, bounds) ? PlacementResult.Applied : PlacementResult.Unavailable;
    }

    public static WindowBounds Calculate(WindowBounds area, MonitorRule rule)
    {
        var left = area.Width * rule.LeftPercent / 100;
        var right = area.Width * (rule.LeftPercent + rule.WidthPercent) / 100;
        var top = area.Height * rule.TopPercent / 100;
        var bottom = area.Height * (rule.TopPercent + rule.HeightPercent) / 100;
        return new(area.X + left, area.Y + top, right - left, bottom - top);
    }
}
