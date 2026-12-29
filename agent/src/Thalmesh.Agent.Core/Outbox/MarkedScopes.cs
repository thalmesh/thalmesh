namespace Thalmesh.Agent.Outbox;

/// <summary>The scopes marked for one outbox pass: every scope when All, else those in Scopes.</summary>
internal sealed record MarkedScopes(bool All, IReadOnlySet<string> Scopes)
{
    /// <summary>Whether the scope is marked.</summary>
    public bool Has(string scope) => All || Scopes.Contains(scope);

    /// <summary>Clears the publish backoff of the marked scopes only: all of it only when every scope is marked.</summary>
    public void ClearBackoff(RetryState retries)
    {
        if (All)
        {
            retries.Clear();
            return;
        }

        foreach (var scope in Scopes)
        {
            retries.Clear(scope);
        }
    }
}
