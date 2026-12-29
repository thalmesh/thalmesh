using System.Text;
using System.Text.Json;
using NATS.Client.Core;

namespace Thalmesh.Hub.Service;

/// <summary>
/// Kicks leaf links through the system account: LEAFZ filtered by account lists them, KICK closes each by its
/// connection id, and a second LEAFZ checks that none of them is still there (kicking again if so). An error reply
/// fails the call, so the pass that asked for it is redone.
/// </summary>
public sealed class SysLeafKicker : ILeafKicker
{
    private const int Rounds = 3;
    private readonly INatsConnection sys;

    /// <summary>Creates a kicker on a system-account connection to the hub server.</summary>
    public SysLeafKicker(INatsConnection sys)
    {
        this.sys = sys;
    }

    /// <inheritdoc />
    public async Task<int> KickScopeLeafsAsync(string scope, CancellationToken ct = default)
    {
        await sys.ConnectAsync();
        var server = sys.ServerInfo?.Id ?? throw new InvalidOperationException("no server info on the system connection");
        var first = await LeafIdsAsync(server, scope, ct);
        var pending = first;
        for (var round = 0; round < Rounds && pending.Count > 0; round++)
        {
            foreach (var id in pending)
            {
                var reply = await sys.RequestAsync<byte[], byte[]>($"$SYS.REQ.SERVER.{server}.KICK", Encoding.UTF8.GetBytes($"{{\"cid\":{id}}}"), cancellationToken: ct);
                ThrowOnError(reply.Data, "KICK");
            }

            var now = await LeafIdsAsync(server, scope, ct);
            pending = pending.Intersect(now).ToList();
        }

        if (pending.Count > 0)
        {
            throw new InvalidOperationException($"leaf links {string.Join(", ", pending)} of {scope} survived {Rounds} kicks");
        }

        return first.Count;
    }

    private async Task<List<ulong>> LeafIdsAsync(string server, string scope, CancellationToken ct)
    {
        var filter = JsonSerializer.Serialize(scope, SysJson.Default.String);
        var reply = await sys.RequestAsync<byte[], byte[]>($"$SYS.REQ.SERVER.{server}.LEAFZ", Encoding.UTF8.GetBytes("{\"account\":" + filter + "}"), cancellationToken: ct);
        using var doc = ThrowOnError(reply.Data, "LEAFZ");
        var ids = new List<ulong>();
        if (doc.RootElement.TryGetProperty("data", out var data) && data.TryGetProperty("leafs", out var leafs) && leafs.ValueKind == JsonValueKind.Array)
        {
            foreach (var l in leafs.EnumerateArray())
            {
                if (l.TryGetProperty("account", out var acc) && acc.GetString() == scope)
                {
                    ids.Add(l.GetProperty("id").GetUInt64());
                }
            }
        }

        return ids;
    }

    private static JsonDocument ThrowOnError(byte[]? data, string what)
    {
        if (data is null || data.Length == 0)
        {
            throw new InvalidOperationException($"{what}: empty reply");
        }

        var doc = JsonDocument.Parse(data);
        if (doc.RootElement.TryGetProperty("error", out var err))
        {
            var text = err.ToString();
            doc.Dispose();
            throw new InvalidOperationException($"{what} failed: {text}");
        }

        return doc;
    }
}
