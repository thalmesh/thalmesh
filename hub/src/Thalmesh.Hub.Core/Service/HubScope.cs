using Google.Protobuf;
using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.KeyValueStore;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Records;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Hub.Service;

/// <summary>
/// The hub service's parts for one scope: its two connections (service user in the scope account, state user in the
/// hub-only account), MAIL, ROSTER and LEASE, the verifier anchored at the scope root, and the API server.
/// </summary>
public sealed class HubScope : IAsyncDisposable
{
    private HubScope(string scope, NatsConnection service, NatsConnection state)
    {
        Scope = scope;
        Service = service;
        State = state;
    }

    public string Scope { get; }

    public NatsConnection Service { get; }

    public NatsConnection State { get; }

    public MailStore Mail { get; private set; } = null!;

    public RosterStore Roster { get; private set; } = null!;

    public IRecordVerifier Verifier { get; private set; } = null!;

    public INatsKVContext StateKv { get; private set; } = null!;

    public HubApiServer Api { get; private set; } = null!;

    /// <summary>Connects both users, creates the buckets, and stores the verified bootstrap records.</summary>
    public static async Task<HubScope> OpenAsync(string url, ServiceScope o, TimeProvider clock, HostUsers host, Action<string> log, CancellationToken ct)
    {
        var root = RootKey(o);
        var s = new HubScope(o.Scope, Connect(url, o.Scope, o.SeedFile, log), Connect(url, o.Scope + "-hub", o.StateSeedFile, log));
        var scopeJs = new NatsJSContext(s.Service);
        var stateJs = new NatsJSContext(s.State);
        await HubBuckets.EnsureAsync(scopeJs, stateJs, o.Scope, ct);
        s.Mail = new MailStore(scopeJs, o.Scope);
        s.StateKv = new NatsKVContext(stateJs);
        s.Verifier = new RecordVerifier(o.Scope, root, clock, host);
        s.Roster = new RosterStore(await s.StateKv.GetStoreAsync(HubBuckets.Roster, ct), s.Verifier);
        var lease = new LeaseStore(await s.StateKv.GetStoreAsync(HubBuckets.Lease, ct), clock);
        var roster = s.Roster;
        host.Add(o.Scope, () => roster.Published);
        s.Api = new HubApiServer(s.Service, o.Scope, s.Roster, lease, s.Verifier, log);
        if (o.BootstrapRecords is not null)
        {
            await s.BootstrapAsync(RosterChunk.Parser.ParseFrom(await File.ReadAllBytesAsync(o.BootstrapRecords, ct)), log, ct);
        }

        return s;
    }

    /// <summary>Verifies and stores records in order; refused ones are logged and skipped.</summary>
    public async Task BootstrapAsync(RosterChunk chunk, Action<string> log, CancellationToken ct)
    {
        foreach (var r in chunk.Records)
        {
            var (v, _) = await Roster.PutAsync(r, ct);
            if (!v.Ok)
            {
                log($"bootstrap record refused in {Scope}: {v.Reason}");
            }
        }
    }

    public async ValueTask DisposeAsync()
    {
        await Service.DisposeAsync();
        await State.DisposeAsync();
    }

    /// <summary>The reply prefix of the hub service's connections.</summary>
    public const string ServiceInboxPrefix = "_INBOX_hubsvc";

    // The trust anchor is checked before anything connects: with a broken one no record could be evaluated.
    private static byte[] RootKey(ServiceScope o)
    {
        var point = new byte[65];
        return Convert.TryFromBase64String(o.RootPublicKey, point, out var n) && n == point.Length && P256.IsPoint(point)
            ? point
            : throw new InvalidDataException($"scope {o.Scope}: root_public_key is not a P-256 point (SEC1 uncompressed, base64)");
    }

    private static NatsConnection Connect(string url, string name, string seedFile, Action<string> log) => LastingConnection.Create(NatsOpts.Default with
    {
        Url = url,
        Name = "thalmesh-hub " + name,
        AuthOpts = SeedFile.Read(seedFile),

        // The hub API answers only _INBOX_* reply subjects; the service's own requests (the lease loop) use this one.
        InboxPrefix = ServiceInboxPrefix,
    }, "hub server, " + name, log);
}
