using Google.Protobuf;
using Microsoft.Extensions.Time.Testing;
using Thalmesh.Agent.Crypto;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Tests.Crypto;

/// <summary>The bounds of a full roster.get (contracts 3.3): it stops after 2048 chunks or 10 minutes, keeping what came before.</summary>
public sealed class RosterPagerTests
{
    [Fact]
    public async Task AHubThatNeverEnds_IsStoppedAfter2048Chunks()
    {
        var revision = 0UL;
        var chunks = 0;
        var get = RosterPager.GetAsync((_, _) => Task.FromResult(new RosterChunk { More = true, Revision = ++revision }.ToByteArray()), new FakeTimeProvider(), CancellationToken.None);

        var error = await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in get)
            {
                chunks++;
            }
        });

        Assert.Equal(RosterPager.MaxChunks, chunks);
        Assert.Contains("stopped", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AGetThatEndsBelowItsLastRevision_Fails()
    {
        var get = RosterPager.GetAsync(
            (after, _) => Task.FromResult((after == 0 ? new RosterChunk { More = true, Revision = 5000 } : new RosterChunk { Revision = 300 }).ToByteArray()),
            new FakeTimeProvider(),
            CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in get)
            {
            }
        });
    }

    [Fact]
    public async Task AGetPastTenMinutes_IsStopped()
    {
        var clock = new FakeTimeProvider();
        var revision = 0UL;
        var chunks = 0;
        var get = RosterPager.GetAsync(
            (_, _) =>
            {
                clock.Advance(TimeSpan.FromMinutes(4));
                return Task.FromResult(new RosterChunk { More = true, Revision = ++revision }.ToByteArray());
            },
            clock,
            CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in get)
            {
                chunks++;
            }
        });

        Assert.Equal(3, chunks);
    }

    [Fact]
    public async Task AChunkOver1MiB_EndsTheGet()
    {
        var big = new RosterChunk { Records = { new SignedRecord { Record = ByteString.CopyFrom(new byte[RosterPager.MaxChunkBytes]) } } }.ToByteArray();
        var get = RosterPager.GetAsync((_, _) => Task.FromResult(big), new FakeTimeProvider(), CancellationToken.None);

        await Assert.ThrowsAsync<InvalidDataException>(async () =>
        {
            await foreach (var _ in get)
            {
            }
        });
    }
}
