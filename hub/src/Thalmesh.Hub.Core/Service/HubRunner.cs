using System.Text.Json;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Records;

namespace Thalmesh.Hub.Service;

/// <summary>Wires the hub service from its options: per scope its connections, buckets and API; the roster loop.</summary>
public static class HubRunner
{
    /// <summary>Parses service options; unknown keys are errors.</summary>
    public static ServiceOptions DecodeOptions(byte[] json, string what = "service options")
    {
        try
        {
            return JsonSerializer.Deserialize(json, HubJsonContext.Default.ServiceOptions)
                ?? throw new InvalidDataException($"{what}: empty");
        }
        catch (JsonException e)
        {
            throw new InvalidDataException($"{what}: {e.Message}", e);
        }
    }

    /// <summary>Runs the hub service (API servers and the roster loop) until ct is cancelled.</summary>
    public static async Task RunAsync(ServiceOptions o, Action<string> log, CancellationToken ct)
    {
        var settings = HubSettingsJson.Decode(await File.ReadAllBytesAsync(o.Settings, ct), o.Settings);
        if (settings.Monitor is null)
        {
            throw new InvalidDataException("the hub service needs the hub server's monitor listener (loopback) to see reloads land");
        }

        using var loadTime = new MonitorConfigLoadTime(settings.Monitor);
        var scopes = new List<HubScope>();
        var disposables = new List<IAsyncDisposable>();
        var host = new HostUsers(settings.Scopes.SelectMany(s => new[] { s.ServiceUser, s.StateUser }).Append(settings.SystemUser));
        await using var sys = SystemConnection(settings, o, log);
        try
        {
            foreach (var sc in o.Scopes)
            {
                scopes.Add(await HubScope.OpenAsync("nats://" + settings.Listen, sc, TimeProvider.System, host, log, ct));
            }

            var source = new StoredRosterSource(scopes.ToDictionary(s => s.Scope, s => (s.Roster, s.Verifier)));
            var reconciler = new HubReconciler(
                source,
                settings,
                o.HubConf,
                SignalReloader.FromPidFile(o.NatsServer, o.PidFile),
                scopes.ToDictionary(s => s.Scope, s => s.Mail),
                new SysLeafKicker(sys),
                loadTime,
                new NatsConfigChecker(o.NatsServer));
            var loop = new HubService(reconciler, scopes.ToDictionary(s => s.Scope, s => s.StateKv), log);
            var (peerRunners, peerOwned) = PeerWiring.Create(o, settings, scopes, log);
            disposables.AddRange(peerOwned);
            await SuperviseAsync(
                t => scopes.Select(s => s.Api.RunAsync(null, t)).Append(loop.RunAsync(t)).Concat(peerRunners.Select(r => r(t))),
                ct);
        }
        finally
        {
            foreach (var d in disposables)
            {
                await d.DisposeAsync();
            }

            foreach (var s in scopes)
            {
                await s.DisposeAsync();
            }
        }
    }

    // If an API server or a loop stops (a subscription failed), stop the whole service so its supervisor restarts
    // it, instead of running on without an API.
    private static async Task SuperviseAsync(Func<CancellationToken, IEnumerable<Task>> start, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var tasks = start(stop.Token).ToList();
        var first = await Task.WhenAny(tasks);
        await stop.CancelAsync();
        await Task.WhenAll(tasks.Select(t => t.ContinueWith(_ => { }, TaskScheduler.Default)));
        if (!ct.IsCancellationRequested)
        {
            await first; // rethrows the failure
            throw new InvalidOperationException("a hub API server or a loop stopped");
        }
    }

    private static NATS.Client.Core.NatsConnection SystemConnection(HubSettings settings, ServiceOptions o, Action<string> log) => LastingConnection.Create(NATS.Client.Core.NatsOpts.Default with
    {
        Url = "nats://" + settings.Listen,
        Name = "thalmesh-hub system",
        AuthOpts = SeedFile.Read(o.SystemSeedFile),
        InboxPrefix = Config.AccountWriter.SystemInboxPrefix,
    }, "hub server, system", log);
}
