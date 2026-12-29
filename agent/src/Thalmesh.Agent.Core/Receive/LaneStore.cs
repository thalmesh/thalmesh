using System.Globalization;
using System.Text.Json;
using Thalmesh.Agent.Storage;
using Thalmesh.Messaging.Rules;

namespace Thalmesh.Agent.Receive;

/// <summary>The LANES bucket: "&lt;scope&gt;.&lt;sender node&gt;.&lt;lane&gt;" → floor and recorded skips.</summary>
public sealed class LaneStore(IKvBucket bucket)
{
    private const int KeptSkips = 64;

    /// <summary>The key of a lane.</summary>
    public static string Key(string scope, string node, string lane) => scope + "." + node + "." + lane;

    /// <summary>The lane's record (floor 0 for a new lane).</summary>
    public async Task<LaneRecord> GetAsync(string key, CancellationToken ct = default)
    {
        var entry = await bucket.GetAsync(key, ct);
        if (entry is null)
        {
            return new LaneRecord();
        }

        try
        {
            return JsonSerializer.Deserialize(entry.Value, ReceiveJsonContext.Default.LaneRecord) ?? new LaneRecord();
        }
        catch (JsonException)
        {
            return new LaneRecord();
        }
    }

    /// <summary>Writes a new floor and appends skipped runs.</summary>
    public async Task SaveAsync(string key, ulong floor, IReadOnlyList<SeqRange> skipped, CancellationToken ct = default)
    {
        var current = await GetAsync(key, ct);
        var skips = current.Skips.Concat(skipped.Select(r => r.From.ToString(CultureInfo.InvariantCulture) + "-" + r.To.ToString(CultureInfo.InvariantCulture)))
            .TakeLast(KeptSkips).ToList();
        var record = new LaneRecord { Floor = Math.Max(floor, current.Floor), Skips = skips };
        await bucket.PutAsync(key, JsonSerializer.SerializeToUtf8Bytes(record, ReceiveJsonContext.Default.LaneRecord), ct);
    }
}
