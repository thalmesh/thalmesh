namespace Thalmesh.Hub.Service;

/// <summary>
/// What one reconcile pass changed: whether the config was applied (written and reloaded), the removed consumers,
/// how many leaf links it closed because users lost rights, and scopes whose roster was unusable this time.
/// </summary>
public sealed record ReconcileResult(bool ConfigChanged, IReadOnlyList<string> RemovedConsumers, int KickedLeafs, IReadOnlyList<string> Problems);
