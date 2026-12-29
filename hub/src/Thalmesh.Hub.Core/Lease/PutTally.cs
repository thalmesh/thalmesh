namespace Thalmesh.Hub.Lease;

/// <summary>A lease put across the scope's hubs: how many answered and how many of those accepted it.</summary>
public sealed record PutTally(int Accepted, int Answered);
