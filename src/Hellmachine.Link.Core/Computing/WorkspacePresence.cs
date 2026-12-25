using Hellmachine.Link.Core.Workspaces;

namespace Hellmachine.Link.Core.Computing;

public sealed class WorkspacePresence(TimeProvider time)
{
    private readonly Lock sync = new();
    private readonly Dictionary<uint, (WorkspaceChanged Change, DateTimeOffset Utc)> workspaces = new();

    public bool Observe(uint session, WorkspaceChanged change)
    {
        lock (sync)
        {
            var now = time.GetUtcNow();
            foreach (var expired in workspaces.Where(entry => now - entry.Value.Utc > TimeSpan.FromSeconds(150))
                .Select(entry => entry.Key).ToArray())
            {
                workspaces.Remove(expired);
            }

            var exists = workspaces.TryGetValue(session, out var previous);
            if (workspaces.Count >= 32 && !exists) { return false; }
            workspaces[session] = (change, now);
            return !exists || previous.Change != change;
        }
    }

    public WorkspaceChanged? Read(uint? session, DateTimeOffset? loggedOn = null)
    {
        lock (sync)
        {
            return session is { } id && workspaces.TryGetValue(id, out var item) &&
                (loggedOn is null || item.Utc >= loggedOn) &&
                time.GetUtcNow() - item.Utc <= TimeSpan.FromSeconds(150) ? item.Change : null;
        }
    }
}

public interface IPresenceSource
{
    Presence Read();
    bool? HasPriorityProcess(uint? sessionId, IReadOnlyList<string> names);
}
