namespace Thalmesh.Hub.Records;

/// <summary>The put refusals whose cause other records can change, as distinct reason texts.</summary>
public static class Refusals
{
    /// <summary>No stored record names the signer's key for this kind of record (yet).</summary>
    public const string UnknownSigner = "unknown signer";

    /// <summary>The signer's key is known, but the signature does not verify under it.</summary>
    public const string BadSignature = "the signature does not verify under the signer's key";
}
