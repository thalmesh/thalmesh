namespace Thalmesh.Agent.Nats.Node;

/// <summary>
/// One leaf connection of the node server as /leafz reports it: its account and the remote's address, and its
/// identity: the node server's id and the connection's id, which is new for every connection (and starts again after
/// a restart of the node server, hence both).
/// </summary>
public sealed record LeafLink(string Account, string Ip, int Port, string Name, ulong Id = 0, string ServerId = "");
