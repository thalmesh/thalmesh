using System.Globalization;
using System.Text;
using Thalmesh.Agent.Storage;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Outbox;

/// <summary>
/// The OUTBOX_SEQ bucket, "&lt;scope&gt;.&lt;lane&gt;": an ordered lane's last assigned seq, or "u" for a lane used
/// unordered. A lane keeps the kind of its first send; the other kind is refused on it. A seq is reserved durably
/// before the envelope that carries it is written, so a crash in between leaves a gap (which the receiver skips after
/// its gap wait) and never hands one seq to two envelopes. Seqs never restart.
/// </summary>
public sealed class SendCounter(IKvBucket bucket)
{
    private static readonly byte[] Unordered = "u"u8.ToArray();

    /// <summary>
    /// Reserves the next seq of an ordered lane (from 1), or records the lane as unordered and returns 0. Returns
    /// null when the lane is already used the other way.
    /// </summary>
    public async Task<ulong?> ReserveAsync(string scope, string lane, bool unordered, CancellationToken ct = default)
    {
        var key = Key(scope, lane);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var current = await bucket.GetAsync(key, ct);
            var isUnordered = current is not null && current.Value.AsSpan().SequenceEqual(Unordered);
            if (current is not null && isUnordered != unordered)
            {
                return null;
            }

            if (unordered)
            {
                return current is not null || await bucket.CreateAsync(key, Unordered, ct) is not null ? 0 : null;
            }

            var last = current is null ? 0 : ulong.Parse(Encoding.ASCII.GetString(current.Value), CultureInfo.InvariantCulture);
            var value = Encoding.ASCII.GetBytes((last + 1).ToString(CultureInfo.InvariantCulture));
            var written = current is null
                ? await bucket.CreateAsync(key, value, ct)
                : await bucket.UpdateAsync(key, value, current.Revision, ct);
            if (written is not null)
            {
                return last + 1;
            }
        }
    }

    /// <summary>Reserves the next seq of an ordered lane; throws when the lane is unordered.</summary>
    public async Task<ulong> NextAsync(string scope, string lane, CancellationToken ct = default) =>
        await ReserveAsync(scope, lane, false, ct) ?? throw new InvalidOperationException($"lane {scope}/{lane} is unordered");

    /// <summary>The OUTBOX_SEQ key of a lane; scope and lane must be valid tokens.</summary>
    public static string Key(string scope, string lane)
    {
        if (!Subjects.IsValidScope(scope) || !Tokens.IsValidName(lane))
        {
            throw new ArgumentException($"invalid scope or lane: {scope}/{lane}");
        }

        return scope + "." + lane;
    }
}
