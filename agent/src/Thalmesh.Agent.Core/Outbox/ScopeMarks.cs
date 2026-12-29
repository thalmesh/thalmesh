namespace Thalmesh.Agent.Outbox;

/// <summary>Scopes marked by other threads for the next outbox pass: some of them, or all.</summary>
internal sealed class ScopeMarks
{
    private readonly HashSet<string> scopes = new(StringComparer.Ordinal);
    private bool all;

    /// <summary>Marks one scope, or all when none is given.</summary>
    public void Add(string? scope)
    {
        lock (scopes)
        {
            if (scope is null)
            {
                all = true;
            }
            else
            {
                scopes.Add(scope);
            }
        }
    }

    /// <summary>The marks set since the last call; null when there are none.</summary>
    public MarkedScopes? Take()
    {
        lock (scopes)
        {
            if (!all && scopes.Count == 0)
            {
                return null;
            }

            var marked = new MarkedScopes(all, new HashSet<string>(scopes, StringComparer.Ordinal));
            all = false;
            scopes.Clear();
            return marked;
        }
    }
}
