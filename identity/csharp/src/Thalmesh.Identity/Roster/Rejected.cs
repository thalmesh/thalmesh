using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

/// <summary>A record Load did not use, with the rule it broke (SPEC.md 2.1). Index is its position in Load's input.</summary>
public sealed record Rejected(int Index, RecordType Type, string Rule, string Reason);
