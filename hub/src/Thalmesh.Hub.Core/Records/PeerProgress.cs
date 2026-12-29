namespace Thalmesh.Hub.Records;

/// <summary>Where one peer refresh of the roster copy stands.</summary>
internal sealed class PeerProgress(ulong after)
{
    /// <summary>The revision to ask after next.</summary>
    public ulong After { get; set; } = after;

    /// <summary>Records stored in this refresh.</summary>
    public int Stored { get; set; }

    /// <summary>Records that passed the rules but could not be written in this refresh.</summary>
    public int Failed { get; set; }
}
