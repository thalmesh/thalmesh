using Thalmesh.Agent.Outbox;
using Thalmesh.Agent.Storage;

namespace Thalmesh.Agent.Tests.Outbox;

/// <summary>From the first version's outbox tests: the seq is gapless per lane, survives restarts, never shared.</summary>
public sealed class SendCounterTests
{
    [Fact]
    public async Task Seq_IsGaplessPerLaneAcrossRestarts()
    {
        var state = new MemoryKvBucket("STATE");
        Assert.Equal(1UL, await new SendCounter(state).NextAsync("scope-a", "main"));
        Assert.Equal(2UL, await new SendCounter(state).NextAsync("scope-a", "main"));
        Assert.Equal(1UL, await new SendCounter(state).NextAsync("scope-a", "other"));
        Assert.Equal(1UL, await new SendCounter(state).NextAsync("work", "main"));
        Assert.Equal(3UL, await new SendCounter(state).NextAsync("scope-a", "main"));
    }

    [Fact]
    public async Task Seq_ConcurrentReservationsNeverShareASeq()
    {
        var state = new MemoryKvBucket("STATE");
        var tasks = Enumerable.Range(0, 50).Select(_ => Task.Run(() => new SendCounter(state).NextAsync("scope-a", "main")));
        var seqs = await Task.WhenAll(tasks);
        Assert.Equal(Enumerable.Range(1, 50).Select(i => (ulong)i), seqs.Order());
    }

    [Fact]
    public void SeqKey_IsScopeDotLaneAndRefusesBadTokens()
    {
        Assert.Equal("scope-a.main", SendCounter.Key("scope-a", "main"));
        Assert.Throws<ArgumentException>(() => SendCounter.Key("scope-a", "a/b"));
        Assert.Throws<ArgumentException>(() => SendCounter.Key("scope-a", string.Empty));
        Assert.Throws<ArgumentException>(() => SendCounter.Key("local", "main"));
    }
}
