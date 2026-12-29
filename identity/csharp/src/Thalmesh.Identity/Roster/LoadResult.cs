namespace Thalmesh.Identity.Roster;

/// <summary>What Load returns: the roster and the records it left out.</summary>
public sealed record LoadResult(ScopeRoster Roster, IReadOnlyList<Rejected> Rejected);
