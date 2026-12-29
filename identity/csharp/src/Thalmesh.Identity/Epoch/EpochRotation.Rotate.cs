using System.Runtime.Versioning;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Epoch;

public static partial class EpochRotation
{
    /// <summary>
    /// Runs one rotation step in the order of contracts 1.3: generate when due, write the private part to the
    /// store (synced), publish the record, and only then report the key as current. It publishes the newest
    /// key's record on every call, also when no rotation is due: the put is idempotent, and a key whose
    /// first publish failed is published on the next call. Once a publish succeeds, every older key not yet
    /// marked is marked superseded at <paramref name="nowUnixMs"/>; deletion counts from there. A failed
    /// publish throws, and the keys stay as they were.
    /// </summary>
    [UnsupportedOSPlatform("windows")]
    public static RotationResult Rotate(
        EpochFileStore store,
        IIdentitySigner signer,
        string scope,
        string nodeId,
        IEpochPublisher publisher,
        long nowUnixMs,
        TimeSpan interval)
    {
        var (listed, unreadable) = store.List();
        var keys = listed.ToList();
        if (Due(keys, nowUnixMs, interval))
        {
            var fresh = EpochKeyPair.Generate(nowUnixMs);
            store.Save(fresh);
            keys.Add(fresh);
        }

        var current = Newest(keys);
        publisher.PublishEpochKey(Record(signer, scope, nodeId, current));
        foreach (var key in keys.Where(k => k.Id != current.Id && k.SupersededAtUnixMs == 0))
        {
            store.MarkSuperseded(key.Id, nowUnixMs);
            key.SupersededAtUnixMs = nowUnixMs;
        }

        var deleted = Deletable(keys, nowUnixMs);
        foreach (var id in deleted)
        {
            store.Delete(id);
        }

        return new RotationResult(current, deleted, unreadable);
    }
}
