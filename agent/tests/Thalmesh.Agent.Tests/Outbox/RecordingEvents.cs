using Thalmesh.Agent.Outbox;

namespace Thalmesh.Agent.Tests.Outbox;

internal sealed class RecordingEvents : IDeliveryEvents
{
    public List<DeliveryEvent> All { get; } = [];

    public void OnChange(DeliveryEvent change) => All.Add(change);

    public List<DeliveryPhase> PhasesOf(string id) => [.. All.Where(e => e.Id == id).Select(e => e.Phase)];
}
