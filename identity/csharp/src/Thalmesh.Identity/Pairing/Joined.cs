using Thalmesh.Identity.Roster;

namespace Thalmesh.Identity.Pairing;

/// <summary>What a completed pairing gives the device to write into its scope config.</summary>
/// <param name="Root">The scope root the bundle was verified under.</param>
/// <param name="Node">This device's valid node record.</param>
/// <param name="Hubs">The scope's valid hubs in preference order, from signed records only; their HubLeafUrls and AppWebsocketUrls are what to dial.</param>
public sealed record Joined(RootKey Root, NodeView Node, IReadOnlyList<NodeView> Hubs);
