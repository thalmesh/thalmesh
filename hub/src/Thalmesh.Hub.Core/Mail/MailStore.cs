using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;
using Thalmesh.Hub.Config;

namespace Thalmesh.Hub.Mail;

/// <summary>
/// The scope's MAIL stream on one hub and its durable consumers. Only the hub service creates them; agents and apps
/// only pull. All operations are idempotent.
/// </summary>
public sealed class MailStore
{
    private readonly INatsJSContext js;
    private readonly string scope;

    /// <summary>Creates a store on the hub service's JetStream context of a scope account.</summary>
    public MailStore(INatsJSContext js, string scope)
    {
        this.js = js;
        this.scope = scope;
    }

    /// <summary>The stream config the contract fixes.</summary>
    public static StreamConfig StreamConfig(string scope) => new(MailNames.Stream, [$"{scope}.node.*.in", $"{scope}.role.*.in"])
    {
        Retention = StreamConfigRetention.Limits,
        Storage = StreamConfigStorage.File,
        NumReplicas = 1,
        // A full mailbox refuses new mail instead of evicting old mail: a flooder can delay a victim's mail, not
        // delete it, because senders keep it in OUTBOX until the end-to-end ack.
        Discard = StreamConfigDiscard.New,
        DiscardNewPerSubject = true,
        MaxAge = TimeSpan.FromDays(7),
        DuplicateWindow = TimeSpan.FromMinutes(15),
        MaxMsgSize = 72 * 1024,
        MaxMsgsPerSubject = 10_000,
        MaxBytes = 1L << 30,
        DenyDelete = true,
        DenyPurge = false,
    };

    /// <summary>Creates or updates MAIL.</summary>
    public async Task EnsureStreamAsync(CancellationToken ct = default) =>
        await Retry(() => js.CreateOrUpdateStreamAsync(StreamConfig(scope), ct).AsTask(), ct);

    /// <summary>Creates or updates the consumer of a node's mailbox.</summary>
    public Task EnsureMailboxConsumerAsync(string mailbox, CancellationToken ct = default) =>
        EnsureConsumerAsync(MailNames.MailboxConsumer(mailbox), MailNames.MailboxSubject(scope, mailbox), ct);

    /// <summary>Creates or updates the consumer of a role's mailbox.</summary>
    public Task EnsureRoleConsumerAsync(string role, CancellationToken ct = default) =>
        EnsureConsumerAsync(MailNames.RoleConsumer(role), MailNames.RoleSubject(scope, role), ct);

    /// <summary>
    /// Waits until the JetStream API answers for MAIL again, as it briefly does not right after a config reload.
    /// </summary>
    public async Task WaitReadyAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (true)
        {
            try
            {
                await js.GetStreamAsync(MailNames.Stream, cancellationToken: ct);
                return;
            }
            catch (Exception e) when (e is NatsNoRespondersException or NatsJSApiNoResponseException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, ct);
            }
        }
    }

    // The JetStream API can drop out for a moment more than once after a config reload: retry for a few seconds.
    private static async Task Retry(Func<Task> call, CancellationToken ct)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (true)
        {
            try
            {
                await call();
                return;
            }
            catch (Exception e) when (e is NatsNoRespondersException or NatsJSApiNoResponseException && DateTime.UtcNow < deadline)
            {
                await Task.Delay(100, ct);
            }
        }
    }

    /// <summary>The durable consumers on MAIL, by name.</summary>
    public async Task<IReadOnlyList<string>> ConsumerNamesAsync(CancellationToken ct = default)
    {
        var names = new List<string>();
        await Retry(
            async () =>
            {
                names.Clear();
                await foreach (var n in js.ListConsumerNamesAsync(MailNames.Stream, ct))
                {
                    names.Add(n);
                }
            },
            ct);
        return names;
    }

    /// <summary>Removes a revoked node's mailbox: its consumer is deleted and its subject purged.</summary>
    public async Task RemoveMailboxAsync(string mailbox, CancellationToken ct = default)
    {
        await DeleteConsumerAsync(MailNames.MailboxConsumer(mailbox), ct);
        await Retry(() => js.PurgeStreamAsync(
            MailNames.Stream,
            new StreamPurgeRequest { Filter = MailNames.MailboxSubject(scope, mailbox) },
            ct).AsTask(), ct);
    }

    /// <summary>Deletes a consumer; a missing one is not an error.</summary>
    public async Task DeleteConsumerAsync(string name, CancellationToken ct = default)
    {
        try
        {
            await Retry(() => js.DeleteConsumerAsync(MailNames.Stream, name, ct).AsTask(), ct);
        }
        catch (NatsJSApiException e) when (e.Error.Code == 404)
        {
        }
    }

    private async Task EnsureConsumerAsync(string name, string filter, CancellationToken ct)
    {
        var cfg = new ConsumerConfig(name)
        {
            FilterSubject = filter,
            DeliverPolicy = ConsumerConfigDeliverPolicy.All,
            AckPolicy = ConsumerConfigAckPolicy.Explicit,
            AckWait = TimeSpan.FromSeconds(60),
            MaxDeliver = -1,
            MaxAckPending = 1000,
        };
        await Retry(() => js.CreateOrUpdateConsumerAsync(MailNames.Stream, cfg, ct).AsTask(), ct);
    }
}
