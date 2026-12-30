using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Lease;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Tests.Records;

/// <summary>Stand-in peer hubs for the roster copy: each serves roster.get from a list of records, or garbage.</summary>
internal sealed class FakePeers : IPeerRequests, IAsyncDisposable
{
    private readonly Dictionary<string, Func<ulong, byte[]?>> serve = new(StringComparer.Ordinal);
    private readonly Dictionary<string, NatsConnection> markers = new(StringComparer.Ordinal);

    public string Self => "hub-self";

    public int ChunkSize { get; init; } = 2;

    /// <summary>Every roster.get asked, as (hub, after_revision).</summary>
    public List<(string Hub, ulong After)> Asked { get; } = [];

    /// <summary>A peer serving these records in pages, revision = index + 1.</summary>
    public void Serves(string hub, IReadOnlyList<SignedRecord> records) => serve[hub] = after =>
    {
        var page = records.Skip((int)after).Take(ChunkSize).ToList();
        var chunk = new RosterChunk { Revision = after + (ulong)page.Count, More = (int)after + page.Count < records.Count };
        chunk.Records.AddRange(page);
        return chunk.ToByteArray();
    };

    /// <summary>A peer serving entries through the hub's own chunking (revisions as given).</summary>
    public void ServesEntries(string hub, Func<IReadOnlyList<(string Key, ulong Revision, SignedRecord Record)>> entries) =>
        serve[hub] = after => Thalmesh.Hub.Records.HubApiServer.Chunk(entries(), after).ToByteArray();

    /// <summary>Takes a peer away (it no longer answers at all).</summary>
    public void Silences(string hub) => serve[hub] = _ => null;

    /// <summary>A peer answering with fixed bytes or (null) not at all.</summary>
    public void Answers(string hub, Func<ulong, byte[]?> answer) => serve[hub] = answer;

    public List<(string Hub, List<INatsConnection> Conns)> Targets() =>
        [(Self, []), .. serve.Keys.Select(h => (h, new List<INatsConnection> { Marker(h) }))];

    public Task<byte[]?> RequestAsync(List<INatsConnection> conns, string subject, byte[] data, CancellationToken ct, TimeSpan? timeout = null, NatsHeaders? headers = null)
    {
        var hub = ((NatsConnection)conns[0]).Opts.Name;
        var after = RosterGet.Parser.ParseFrom(data).AfterRevision;
        Asked.Add((hub, after));
        return Task.FromResult(serve[hub](after));
    }

    public async ValueTask DisposeAsync()
    {
        foreach (var m in markers.Values)
        {
            await m.DisposeAsync();
        }
    }

    // A connection that is never opened, only used to tell the peers apart.
    private NatsConnection Marker(string hub) =>
        markers.TryGetValue(hub, out var m) ? m : markers[hub] = new NatsConnection(NatsOpts.Default with { Name = hub });
}
