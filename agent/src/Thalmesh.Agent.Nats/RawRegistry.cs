using NATS.Client.Core;

namespace Thalmesh.Agent.Nats;

/// <summary>A serializer registry that only knows raw bytes: no reflection, no JSON, AOT-clean.</summary>
public sealed class RawRegistry : INatsSerializerRegistry
{
    /// <summary>The shared instance.</summary>
    public static readonly RawRegistry Instance = new();

    /// <inheritdoc/>
    public INatsSerialize<T> GetSerializer<T>() => NatsRawSerializer<T>.Default;

    /// <inheritdoc/>
    public INatsDeserialize<T> GetDeserializer<T>() => NatsRawSerializer<T>.Default;
}
