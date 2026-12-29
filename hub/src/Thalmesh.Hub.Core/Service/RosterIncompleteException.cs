namespace Thalmesh.Hub.Service;

/// <summary>
/// The stored roster does not make this host a hub of a configured scope yet (no ScopeRecord, or this node is not in
/// its hub list). The hub keeps its current config and waits for the next roster change.
/// </summary>
public sealed class RosterIncompleteException(string message) : Exception(message);
