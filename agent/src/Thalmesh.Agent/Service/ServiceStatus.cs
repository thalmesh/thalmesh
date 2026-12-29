namespace Thalmesh.Agent.Host.Service;

/// <summary>What the system says about one of the node's services (agent or nats-server).</summary>
public sealed record ServiceStatus(string Name, bool Installed, bool Running, int? Pid, string Detail);
