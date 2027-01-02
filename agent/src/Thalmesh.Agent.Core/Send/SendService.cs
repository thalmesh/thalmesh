using Thalmesh.Agent.Outbox;
using Thalmesh.Messaging;

namespace Thalmesh.Agent.Send;

/// <summary>
/// Serves local send requests (local.v1.out.{scope}.{kind}): a repeated idempotency key gets the first answer;
/// otherwise the Body is stamped, sealed and filed in OUTBOX before the reply says QUEUED (contracts 2.2, 5.1).
/// The OUTBOX entry carries its key's hash, so OUTBOX_IDEM is rebuilt from OUTBOX at start and a crash between the
/// two writes never sends a repeat twice. One request at a time, so a repeat that races its original finds it.
/// </summary>
public sealed class SendService(EnvelopeFactory factory, OutboxSender outbox, IdempotencyStore idempotency)
{
    private const int IdemTries = 3;
    private readonly SemaphoreSlim gate = new(1, 1);
    private bool rebuilt;

    /// <summary>Handles one request.</summary>
    public async Task<SendReply> SendAsync(SendRequest request, CancellationToken ct = default)
    {
        await gate.WaitAsync(ct);
        try
        {
            await RebuildAsync(ct);
            var hash = string.IsNullOrEmpty(request.IdempotencyKey) || !Subjects.IsValidScope(request.Scope)
                ? null
                : IdempotencyStore.Hash(request.IdempotencyKey);
            if (hash is not null && await idempotency.GetAsync(request.Scope, hash, ct) is { } first)
            {
                return first;
            }

            var (entry, reply) = await factory.CreateAsync(request, ct);
            if (entry is null)
            {
                return reply;
            }

            if (!await AddAsync(entry with { IdemHash = hash }, ct))
            {
                return SendReply.Reject("envelope id collision");
            }

            if (hash is null)
            {
                return reply;
            }

            if (await RememberAsync(request.Scope, hash, reply, ct))
            {
                await ForgetIfGivenUpAsync(request.Scope, hash, entry.Id, reply.EnvelopeId, ct);
                return reply;
            }

            // The key could not be remembered: take the entry back so a retry of the request cannot send twice.
            // If a pass published it meanwhile it stays; the rebuild at the next start remembers its key.
            return await outbox.WithdrawAsync(request.Scope, entry.Id, ct)
                ? SendReply.Reject("not filed: the agent's store failed, send again")
                : reply;
        }
        finally
        {
            gate.Release();
        }
    }

    // A failed add may still have filed the entry: the next request puts its key back first, so a repeat finds it.
    private async Task<bool> AddAsync(OutboxEntry entry, CancellationToken ct)
    {
        try
        {
            return await outbox.AddAsync(entry, ct);
        }
        catch
        {
            rebuilt = false;
            throw;
        }
    }

    private async Task<bool> RememberAsync(string scope, string hash, SendReply reply, CancellationToken ct)
    {
        for (var i = 0; i < IdemTries; i++)
        {
            try
            {
                await idempotency.PutAsync(scope, hash, reply, ct);
                return true;
            }
            catch (Exception e) when (e is not OperationCanceledException)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(50 * (i + 1)), ct);
            }
        }

        return false;
    }

    // The entry can be given up before its key is written (a revoked addressee at once, a pass meanwhile); the outbox
    // found no key to forget then.
    private async Task ForgetIfGivenUpAsync(string scope, string hash, string id, byte[] envelopeId, CancellationToken ct)
    {
        var state = await outbox.StateAsync(scope, id, ct);
        if (state.Phase is DeliveryPhase.Dropped or DeliveryPhase.Expired)
        {
            await idempotency.ForgetAsync(scope, hash, envelopeId, ct);
        }
    }

    // Puts back the OUTBOX_IDEM entries a crash between the OUTBOX write and the OUTBOX_IDEM write left out.
    private async Task RebuildAsync(CancellationToken ct)
    {
        if (rebuilt)
        {
            return;
        }

        foreach (var entry in (await outbox.EntriesAsync(ct)).Where(e => e.IdemHash is not null))
        {
            if (await idempotency.GetAsync(entry.Scope, entry.IdemHash!, ct) is null)
            {
                var reply = new SendReply(Convert.FromHexString(entry.Id), entry.Seq, SendState.Queued, string.Empty);
                await idempotency.PutAsync(entry.Scope, entry.IdemHash!, reply, ct);
                await ForgetIfGivenUpAsync(entry.Scope, entry.IdemHash!, entry.Id, reply.EnvelopeId, ct);
            }
        }

        rebuilt = true;
    }
}
