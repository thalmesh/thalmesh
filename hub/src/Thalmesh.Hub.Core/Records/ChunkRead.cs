namespace Thalmesh.Hub.Records;

/// <summary>What one roster.get request to a peer gave.</summary>
internal enum ChunkRead
{
    /// <summary>A usable chunk.</summary>
    Chunk,

    /// <summary>No answer.</summary>
    Unreachable,

    /// <summary>An answer that is not a usable chunk.</summary>
    Garbage,
}
