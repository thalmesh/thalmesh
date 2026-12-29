namespace Thalmesh.Identity.Pairing;

/// <summary>What the approver adds when it signs: roles and hub URLs come from its flags, never from defaults. PeerNatsUser is the hub's peer user (hubs only, contracts 3.3).</summary>
public sealed record Grant(
    IReadOnlyList<string> RolesAllowed,
    IReadOnlyList<string> HubLeafUrls,
    IReadOnlyList<string> AppWebSocketUrls,
    long EnrolledAtUnixMs,
    string PeerNatsUser = "");
