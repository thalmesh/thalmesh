namespace Thalmesh.Agent.Outbox;

/// <summary>A sent envelope's phase at a moment; mirrors thalmesh.local.v1.EnvelopeState.</summary>
public sealed record DeliveryEvent(string Scope, string Id, DeliveryPhase Phase, long AtMs, uint Attempts, string Reason);
