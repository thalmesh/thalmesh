namespace Thalmesh.Hub.Records;

/// <summary>A verification outcome: the ROSTER key to store under, or why the record was refused.</summary>
public sealed record VerifyResult(bool Ok, string Key, string Reason)
{
    /// <summary>Accepted, to be stored under key.</summary>
    public static VerifyResult Yes(string key) => new(true, key, "");

    /// <summary>Refused.</summary>
    public static VerifyResult No(string reason) => new(false, "", reason);
}
