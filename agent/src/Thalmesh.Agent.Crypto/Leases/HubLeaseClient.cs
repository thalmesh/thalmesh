using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Messaging;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto.Leases;

/// <summary>
/// <see cref="IHubLeases"/> on a scope's connection. A node's leaf is on one hub at a time, so the hub that answers is
/// the only one the node can reach now.
/// </summary>
public sealed class HubLeaseClient(INatsConnection connection, string scope, TimeSpan timeout) : IHubLeases
{
    private static readonly NatsRawSerializer<byte[]> Raw = NatsRawSerializer<byte[]>.Default;

    /// <inheritdoc/>
    public Task<byte[]?> GetAsync(string role, CancellationToken ct) =>
        RequestAsync(Subjects.HubLeaseGet(scope), new LeaseGet { Role = role }.ToByteArray(), ct);

    /// <inheritdoc/>
    public async Task<PutResult?> PutAsync(SignedRecord lease, CancellationToken ct)
    {
        var reply = await RequestAsync(Subjects.HubLeasePut(scope), lease.ToByteArray(), ct);
        try
        {
            return reply is null ? null : PutResult.Parser.ParseFrom(reply);
        }
        catch (InvalidProtocolBufferException)
        {
            return null;
        }
    }

    private async Task<byte[]?> RequestAsync(string subject, byte[] request, CancellationToken ct)
    {
        try
        {
            var reply = await connection.RequestAsync(subject, request, requestSerializer: Raw, replySerializer: Raw, replyOpts: new NatsSubOpts { Timeout = timeout }, cancellationToken: ct);
            return reply.Data ?? [];
        }
        catch (Exception e) when (e is NatsException or TimeoutException or OperationCanceledException && !ct.IsCancellationRequested)
        {
            return null;
        }
    }
}
