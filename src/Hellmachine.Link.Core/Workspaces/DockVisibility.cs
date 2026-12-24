namespace Hellmachine.Link.Core.Workspaces;

public enum DockTransition { Keep, Show, Hide }

public static class DockVisibility
{
    public static DockTransition Evaluate(DockOptions options, bool visible, bool edge,
        bool engaged, TimeSpan idle)
    {
        if (!options.Enabled || options.Hidden)
        {
            return visible ? DockTransition.Hide : DockTransition.Keep;
        }

        if (!visible)
        {
            return edge || !options.AutoHide ? DockTransition.Show : DockTransition.Keep;
        }

        return options.AutoHide && !engaged && idle.TotalMilliseconds >= options.HideDelayMs
            ? DockTransition.Hide : DockTransition.Keep;
    }
}
