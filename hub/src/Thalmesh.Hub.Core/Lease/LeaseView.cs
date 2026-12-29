namespace Thalmesh.Hub.Lease;

/// <summary>A hub-role lease as one reachable hub reported it.</summary>
/// <param name="Holder">The node holding the role.</param>
/// <param name="Epoch">The lease epoch; a takeover raises it by exactly 1.</param>
/// <param name="RenewedAtUnixMs">The holder's own renewal stamp; only compared for change, never against a clock.</param>
/// <param name="HolderValid">
/// False when the stored lease no longer verifies (holder revoked, re-enrolled or no longer allowed the role): it is
/// void, and the next valid put takes over with epoch + 1 at once (contract 3.3). Its epoch is still carried.
/// </param>
public sealed record LeaseView(string Holder, ulong Epoch, long RenewedAtUnixMs, bool HolderValid = true);
