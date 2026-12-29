using Thalmesh.Hub.Config;
using Thalmesh.Hub.Roster;

namespace Thalmesh.Hub.Cli;

/// <summary>The thalmesh-hub command line.</summary>
internal static class Commands
{
    private const string Usage = """
        usage:
          thalmesh-hub config render --settings <hub.json> --roster <scope>=<snapshot.json> [--roster ...] [--out <hub.conf>]
          thalmesh-hub run --service <service.json>

        config render: renders the hub server's nats-server config; without --out it prints it.
        run: the hub service; reconciles the hub server with the roster until stopped (SIGINT/SIGTERM).
        """;

    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length >= 2 && args[0] == "config" && args[1] == "render")
        {
            return await RenderAsync(args[2..]);
        }

        if (args.Length == 3 && args[0] == "run" && args[1] == "--service")
        {
            return await RunServiceAsync(args[2]);
        }

        Console.Error.Write(Usage);
        return 2;
    }

    private static async Task<int> RunServiceAsync(string path)
    {
        using var cts = new CancellationTokenSource();
        Console.CancelKeyPress += (_, e) =>
        {
            e.Cancel = true;
            cts.Cancel();
        };
        using var term = System.Runtime.InteropServices.PosixSignalRegistration.Create(
            System.Runtime.InteropServices.PosixSignal.SIGTERM,
            c =>
            {
                c.Cancel = true;
                cts.Cancel();
            });
        try
        {
            var o = Service.HubRunner.DecodeOptions(await File.ReadAllBytesAsync(path), path);
            await Service.HubRunner.RunAsync(o, m => Console.Error.WriteLine("thalmesh-hub: " + m), cts.Token);
            return 0;
        }
        catch (OperationCanceledException) when (cts.IsCancellationRequested)
        {
            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Console.Error.WriteLine("thalmesh-hub: " + e.Message);
            return 1;
        }
    }

    private static async Task<int> RenderAsync(string[] args)
    {
        string? settingsPath = null, outPath = null;
        var rosters = new Dictionary<string, string>();
        for (var i = 0; i < args.Length; i++)
        {
            var value = i + 1 < args.Length ? args[i + 1] : null;
            switch (args[i])
            {
                case "--settings" when value is not null:
                    settingsPath = value;
                    i++;
                    break;
                case "--out" when value is not null:
                    outPath = value;
                    i++;
                    break;
                case "--roster" when value is not null && value.Contains('='):
                    var eq = value.IndexOf('=');
                    rosters[value[..eq]] = value[(eq + 1)..];
                    i++;
                    break;
                default:
                    Console.Error.Write(Usage);
                    return 2;
            }
        }

        if (settingsPath is null)
        {
            Console.Error.Write(Usage);
            return 2;
        }

        try
        {
            var settings = HubSettingsJson.Decode(await File.ReadAllBytesAsync(settingsPath), settingsPath);
            var source = new FileRosterSource(rosters);
            var snapshots = new List<RosterSnapshot>();
            foreach (var scope in rosters.Keys.Order(StringComparer.Ordinal))
            {
                snapshots.Add(await source.SnapshotAsync(scope));
            }

            var text = HubConfigRenderer.Render(snapshots, settings);
            if (outPath is null)
            {
                Console.Out.Write(text);
            }
            else
            {
                await ConfigFile.WriteAtomicAsync(outPath, text);
            }

            return 0;
        }
        catch (Exception e) when (e is InvalidDataException or IOException)
        {
            Console.Error.WriteLine("thalmesh-hub: " + e.Message);
            return 1;
        }
    }
}
