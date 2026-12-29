namespace Thalmesh.Hub.Records;

/// <summary>What the hub-to-hub roster copy did, since start (thread-safe counters).</summary>
public sealed class CopyCounters
{
    private long stored;
    private long known;
    private long refused;
    private long failed;
    private long chunks;
    private long garbage;
    private long unreachable;
    private long cut;

    /// <summary>Records stored here from a peer.</summary>
    public long Stored => Interlocked.Read(ref stored);

    /// <summary>Records a peer served that were already stored (or older than what is).</summary>
    public long Known => Interlocked.Read(ref known);

    /// <summary>Records refused by the put rules (re-offered at the next full refresh).</summary>
    public long Refused => Interlocked.Read(ref refused);

    /// <summary>Records that passed the rules but could not be written (bucket full, I/O); the copy kept going.</summary>
    public long Failed => Interlocked.Read(ref failed);

    /// <summary>Chunks read from peers.</summary>
    public long Chunks => Interlocked.Read(ref chunks);

    /// <summary>Answers that were not a RosterChunk, or chunks that made no progress.</summary>
    public long Garbage => Interlocked.Read(ref garbage);

    /// <summary>Peer refreshes that got no answer.</summary>
    public long Unreachable => Interlocked.Read(ref unreachable);

    /// <summary>Peer refreshes stopped at 2048 chunks or 10 minutes.</summary>
    public long Cut => Interlocked.Read(ref cut);

    internal void AddStored() => Interlocked.Increment(ref stored);

    internal void AddKnown() => Interlocked.Increment(ref known);

    internal void AddRefused() => Interlocked.Increment(ref refused);

    internal void AddFailed() => Interlocked.Increment(ref failed);

    internal void AddChunk() => Interlocked.Increment(ref chunks);

    internal void AddGarbage() => Interlocked.Increment(ref garbage);

    internal void AddUnreachable() => Interlocked.Increment(ref unreachable);

    internal void AddCut() => Interlocked.Increment(ref cut);

    /// <inheritdoc />
    public override string ToString() =>
        $"stored {Stored}, known {Known}, refused {Refused}, failed {Failed}, chunks {Chunks}, garbage {Garbage}, unreachable {Unreachable}, cut {Cut}";
}
