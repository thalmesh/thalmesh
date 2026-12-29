namespace Thalmesh.Hub.Roster;

/// <summary>Device kinds of a NodeRecord that have a mailbox.</summary>
public static class DeviceKind
{
    /// <summary>A Mac or server running the node agent; it connects as a leaf.</summary>
    public const string Node = "node";

    /// <summary>A phone or the desktop app; it connects over WebSocket.</summary>
    public const string App = "app";
}
