using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Identity;

/// <summary>
/// What step 3's Seal takes (contracts 1.6): the serialized Body, the routing header (the sealer sets its size
/// bucket after padding), and the recipients' epoch keys. The signer is this node's identity key of the scope.
/// </summary>
public sealed record SealInput(string Scope, byte[] Body, RoutingHeader Header, IReadOnlyList<EpochPublicKey> Recipients);
