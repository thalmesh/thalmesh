namespace Thalmesh.Agent.Crypto;

/// <summary>What the copy could not keep.</summary>
public sealed partial class RosterCopy
{
    private readonly Dictionary<string, long> unstored = new(StringComparer.Ordinal);
    private long signerCapRefusals;
    private long writeFailures;

    /// <summary>Writes to the bucket that failed (and were skipped), since start.</summary>
    public long WriteFailures => Interlocked.Read(ref writeFailures);

    /// <summary>
    /// How often a record of scope passed the checks and is still not in the copy, since start: its write failed, or
    /// its signer reached its bound. While that number stands still, the copy holds every valid record offered.
    /// </summary>
    public long Unstored(string scope)
    {
        lock (gate)
        {
            return unstored.GetValueOrDefault(scope);
        }
    }

    private void CountUnstored(string scope)
    {
        lock (gate)
        {
            unstored[scope] = unstored.GetValueOrDefault(scope) + 1;
        }
    }

    /// <summary>Records refused because their signer reached its bound (reason signer_cap), since start.</summary>
    public long SignerCapRefusals => Interlocked.Read(ref signerCapRefusals);
}
