namespace Thalmesh.Hub.Lease;

/// <summary>What a hub service does with the hub role after one look at the reachable hubs.</summary>
/// <param name="Action">The action.</param>
/// <param name="Epoch">The epoch to sign for Renew and TakeOver.</param>
/// <param name="Reason">Why, in one line, for the log and the report to the user.</param>
/// <param name="FailBack">A takeover by a more preferred hub while the holder's lease is fresh.</param>
public sealed record LeaseDecision(LeaseAction Action, ulong Epoch, string Reason, bool FailBack = false);
