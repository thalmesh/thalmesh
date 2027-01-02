namespace Thalmesh.Agent.Outbox;

/// <summary>
/// In-memory backoff of failed publishes, per entry: tries and the next allowed attempt. Nothing is parked; an entry
/// is tried until a hub stores it or its deadline passes. A restart or reconnect forgets the backoff.
/// </summary>
internal sealed class RetryState(OutboxOptions options)
{
    private readonly Dictionary<string, (int Tries, DateTimeOffset Next)> tries = new(StringComparer.Ordinal);

    /// <summary>Keys of entries in backoff.</summary>
    public IReadOnlyCollection<string> Retrying => tries.Keys;

    /// <summary>
    /// True while the entry waits out its backoff. A wait longer than the backoff itself means the clock was set back:
    /// it is over.
    /// </summary>
    public bool Waiting(string key, DateTimeOffset now) =>
        tries.TryGetValue(key, out var t) && now < t.Next && t.Next - now <= options.Backoff(t.Tries);

    /// <summary>Failed tries so far.</summary>
    public int Tries(string key) => tries.TryGetValue(key, out var t) ? t.Tries : 0;

    /// <summary>Records a failed publish.</summary>
    public void Fail(string key, DateTimeOffset now)
    {
        var n = Tries(key) + 1;
        tries[key] = (n, now + options.Backoff(n));
    }

    /// <summary>Forgets an entry after a success or its removal.</summary>
    public void Forget(string key) => tries.Remove(key);

    /// <summary>Clears every backoff (reconnect of all scopes).</summary>
    public void Clear() => tries.Clear();

    /// <summary>Clears the backoff of one scope's entries (keys "&lt;scope&gt;.&lt;id&gt;").</summary>
    public void Clear(string scope)
    {
        foreach (var key in tries.Keys.Where(k => k.StartsWith(scope + ".", StringComparison.Ordinal)).ToList())
        {
            tries.Remove(key);
        }
    }
}
