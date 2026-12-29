using Google.Protobuf;
using NATS.Client.Core;
using Thalmesh.Hub.Config;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Records;

/// <summary>
/// Puts the records a peer serves through the normal put rules for the roster copy. Records already stored are
/// skipped before any signature check. A record refused because its signer is not known yet, or is at its cap, is
/// remembered by its exact bytes and skipped until the set of known signers differs from the set when the memory
/// started; other refusals are not remembered, and a remembered record never stands for another record with the same
/// content (a forged twin from one peer cannot hide the genuine record from another).
/// </summary>
internal sealed class CopyPutter
{
    private readonly string scope;
    private readonly RosterStore roster;
    private readonly INatsConnection own;
    private readonly CopyCounters counters;
    private readonly Action<string> log;
    private readonly HashSet<string> refused = new(StringComparer.Ordinal);
    private HashSet<string> refusedUnder = new(StringComparer.Ordinal);

    public CopyPutter(string scope, RosterStore roster, INatsConnection own, CopyCounters counters, Action<string> log)
    {
        this.scope = scope;
        this.roster = roster;
        this.own = own;
        this.counters = counters;
        this.log = log;
    }

    /// <summary>
    /// True when the known signers changed since records were refused: the refusals are forgotten, and the caller
    /// reads its peers from the start again so they are offered once more.
    /// </summary>
    public bool SignersChanged()
    {
        var changed = refused.Count > 0 && !refusedUnder.SetEquals(roster.KnownSigners);
        if (changed)
        {
            refused.Clear();
        }

        return changed;
    }

    public async Task<PutOutcome?> PutAsync(SignedRecord r, CancellationToken ct)
    {
        if (refused.Contains(BytesKey(r)))
        {
            counters.AddRefused();
            return PutOutcome.Refused;
        }

        if (await roster.HoldsAsync(r, ct))
        {
            counters.AddKnown();
            return PutOutcome.Identical;
        }

        if (PutPrecheck.Check(r.ToByteArray(), roster.KnownSigners, out var parsed) is { } why)
        {
            return Refuse(r, why);
        }

        (VerifyResult Verdict, PutOutcome Outcome) put;
        try
        {
            put = await roster.PutAsync(parsed!, ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            counters.AddFailed(); // bucket full, I/O: keep going with the rest
            log($"roster copy: could not store a {r.Type} record: {e.Message}");
            return null;
        }

        return await CountAsync(parsed!, put.Verdict, put.Outcome, ct);
    }

    private async Task<PutOutcome?> CountAsync(SignedRecord r, VerifyResult verdict, PutOutcome outcome, CancellationToken ct)
    {
        if (!verdict.Ok || outcome == PutOutcome.Refused)
        {
            return Refuse(r, verdict.Reason);
        }

        if (outcome != PutOutcome.Stored)
        {
            counters.AddKnown();
            return outcome;
        }

        counters.AddStored();
        try
        {
            await own.PublishAsync(HubApi.RosterWatch(scope), r.ToByteArray(), cancellationToken: ct);
        }
        catch (Exception e) when (!ct.IsCancellationRequested)
        {
            log($"roster copy: stored a {r.Type} record but could not announce it on roster.watch: {e.Message}");
        }

        return outcome;
    }

    // The refusals other records can undo: the signer is not known yet, or it is at its cap. A bad signature or a bad
    // shape never turns into a store and is not remembered (each is checked again, cheaply, when offered).
    private static bool SignerMayFix(string reason) => reason == Refusals.UnknownSigner || reason == SignerBounds.CapReason;

    private static string BytesKey(SignedRecord r) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(r.ToByteArray()));

    private PutOutcome Refuse(SignedRecord r, string reason)
    {
        counters.AddRefused();
        if (SignerMayFix(reason))
        {
            if (refused.Count == 0)
            {
                // The signers as they were when the memory started: any change after that may let a refused record pass.
                refusedUnder = new HashSet<string>(roster.KnownSigners, StringComparer.Ordinal);
            }

            refused.Add(BytesKey(r));
        }

        if (reason == SignerBounds.CapReason)
        {
            log($"roster copy: a {r.Type} record refused, its signer {RosterState.Hex(r.Signature!.KeyId)} is at its cap");
        }

        return PutOutcome.Refused;
    }
}
