namespace Thalmesh.Hub.Records;

/// <summary>How one peer refresh of the roster copy ended.</summary>
internal enum PeerRead
{
    /// <summary>Read to the end.</summary>
    Complete,

    /// <summary>The peer did not answer at all (not reachable this time).</summary>
    Unreachable,

    /// <summary>Cut short: garbage, a later timeout, or the chunk and time limits.</summary>
    Partial,
}
