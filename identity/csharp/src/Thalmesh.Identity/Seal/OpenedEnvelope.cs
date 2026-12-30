using Thalmesh.Identity.Keys;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>A verified envelope: the Body, its signer's node and the identity key that signed it.</summary>
public sealed record OpenedEnvelope(Body Body, byte[] BodyBytes, string SignerNode, KeyId SignerKeyId);
