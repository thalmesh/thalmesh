using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The paging of a full roster.get (contracts 3.3): chunk after chunk, each handed out as it arrives so the caller
/// stores it before the next is fetched; no total count ends it. A chunk over <see cref="MaxChunkBytes"/>, a revision
/// that does not advance or that goes back at the end (another hub answered, or its store is new), or a get past <see cref="MaxChunks"/> chunks or <see cref="MaxDuration"/> ends it with an
/// error; what arrived before stays stored.
/// </summary>
public static class RosterPager
{
    /// <summary>Most bytes one roster.get reply (one chunk) may carry.</summary>
    public const long MaxChunkBytes = 1024 * 1024;

    /// <summary>Most chunks one full get fetches before it stops.</summary>
    public const int MaxChunks = 2048;

    /// <summary>Longest one full get runs before it stops.</summary>
    public static readonly TimeSpan MaxDuration = TimeSpan.FromMinutes(10);

    /// <summary>Pages through fetch (after_revision to reply bytes), timing the get on clock.</summary>
    public static async IAsyncEnumerable<IReadOnlyList<SignedRecord>> GetAsync(
        Func<ulong, CancellationToken, Task<byte[]>> fetch,
        TimeProvider clock,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        var started = clock.GetTimestamp();
        ulong after = 0;
        for (var chunks = 1; ; chunks++)
        {
            if (chunks > MaxChunks || clock.GetElapsedTime(started) > MaxDuration)
            {
                throw new InvalidDataException("roster get stopped after " + MaxChunks + " chunks or " + MaxDuration);
            }

            var reply = await fetch(after, ct);
            if (reply.Length > MaxChunkBytes)
            {
                throw new InvalidDataException("roster get chunk exceeds " + MaxChunkBytes + " bytes");
            }

            var chunk = RosterChunk.Parser.ParseFrom(reply);
            if (!chunk.More && chunk.Revision < after)
            {
                throw new InvalidDataException("roster get ended at a revision below the last one");
            }

            yield return [.. chunk.Records];
            if (!chunk.More)
            {
                yield break;
            }

            if (chunk.Revision <= after)
            {
                throw new InvalidDataException("roster get revision did not advance");
            }

            after = chunk.Revision;
        }
    }
}
