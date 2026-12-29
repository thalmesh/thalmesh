using Thalmesh.Identity.Epoch;
using Thalmesh.Identity.Keys;

namespace Thalmesh.Identity.Tests;

public class EpochDeletionVectorTests
{
    [Fact]
    public void EveryCaseDeletesTheKeysItNames()
    {
        foreach (var vector in VectorFile.Load("epoch/deletion.json").Items("cases"))
        {
            var labels = new Dictionary<KeyId, string>();
            var keys = new List<EpochKeyPair>();
            foreach (var k in vector.Items("keys"))
            {
                // Only the times matter to the rule, so any key material stands in; the label maps its id back.
                var scalar = new byte[32];
                scalar[31] = (byte)(keys.Count + 1);
                var key = EpochKeyPair.FromScalar(scalar, k.GetProperty("created_at_unix_ms").GetInt64());
                key.SupersededAtUnixMs = k.GetProperty("superseded_at_unix_ms").GetInt64();
                labels[key.Id] = k.Text("epoch_key_id");
                keys.Add(key);
            }

            var got = EpochRotation.Deletable(keys, vector.GetProperty("now_unix_ms").GetInt64()).Select(id => labels[id]).Order(StringComparer.Ordinal);
            var want = vector.Items("deletable").Select(d => d.GetString()!).Order(StringComparer.Ordinal);
            Assert.True(want.SequenceEqual(got), vector.Text("name"));
        }
    }
}
