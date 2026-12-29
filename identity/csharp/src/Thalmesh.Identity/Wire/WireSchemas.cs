namespace Thalmesh.Identity.Wire;

/// <summary>
/// String field numbers of every message the library parses, copied by hand from
/// thalmesh-messaging's roster.proto and body.proto. A new string field in one of these messages has to
/// be added here; the Utf8Tests check the numbers against the generated descriptors.
/// </summary>
internal static class WireSchemas
{
    internal static readonly WireSchema Scope = new([1, 3]);
    internal static readonly WireSchema Admin = new([1, 4, 6]);
    internal static readonly WireSchema Node = new([1, 2, 6, 7, 8, 9, 10, 12]);
    internal static readonly WireSchema EpochKey = new([1, 2]);
    internal static readonly WireSchema Revocation = new([1, 3, 6, 7]);
    internal static readonly WireSchema Lease = new([1, 2, 3]);
    internal static readonly WireSchema Claim = new([1, 2, 3]);
    internal static readonly WireSchema JoinRequest = new([1, 2, 5, 6]);
    internal static readonly WireSchema JoinBundle = new([4, 5]);

    internal static readonly WireSchema Body = new(
        [2, 4, 5, 14, 17],
        (3, new WireSchema([1, 2])),
        (8, new WireSchema([1, 2])));
}
