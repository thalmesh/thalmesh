namespace Thalmesh.Agent.Outbox;

/// <summary>The last phases of envelopes that left the outbox, so a query shortly after still gets an answer.</summary>
internal sealed class SettledStates(int capacity = 4096)
{
    private readonly Dictionary<string, DeliveryEvent> states = new(StringComparer.Ordinal);
    private readonly Queue<string> order = new();

    public void Add(string key, DeliveryEvent state)
    {
        if (states.TryAdd(key, state))
        {
            order.Enqueue(key);
        }
        else
        {
            states[key] = state;
        }

        while (order.Count > capacity)
        {
            states.Remove(order.Dequeue());
        }
    }

    public DeliveryEvent? Get(string key) => states.GetValueOrDefault(key);
}
