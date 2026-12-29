namespace Thalmesh.Agent.Identity;

/// <summary>A node's current epoch key in one scope: id (16 bytes), SEC1 public key (65 bytes), creation time.</summary>
public sealed record EpochPublicKey(string Scope, string NodeId, byte[] KeyId, byte[] PublicKey, long CreatedAtMs);
