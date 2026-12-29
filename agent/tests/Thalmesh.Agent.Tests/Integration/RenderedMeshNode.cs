using Thalmesh.Agent.Nats.Node;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>One node of a <see cref="RenderedMesh"/>: its mailbox, rendered config, server and nkey users.</summary>
internal sealed record RenderedMeshNode(string Mailbox, NodeConfigFile Config, NatsServerProcess Server, NodeUsers Keys);
