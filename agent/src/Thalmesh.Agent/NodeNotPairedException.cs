namespace Thalmesh.Agent.Host;

/// <summary>The config names no scope and pairing wrote no scope file yet: the node is not paired.</summary>
public sealed class NodeNotPairedException()
    : Exception("config: this node has no scopes yet; pair it first (thalmesh setup)");
