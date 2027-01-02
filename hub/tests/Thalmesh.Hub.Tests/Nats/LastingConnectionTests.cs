using System.Collections.Concurrent;
using System.Diagnostics;
using NATS.Client.Core;

namespace Thalmesh.Hub.Tests.Nats;

public sealed class LastingConnectionTests
{
    [Fact]
    public async Task ALoginRefusedForAWhile_IsRetriedUntilItIsTaken_AndSaidInTheLog()
    {
        var bin = TestData.NatsServer() ?? throw new InvalidOperationException("nats-server missing: scripts/fetch-tools.sh");
        var listen = NatsServerProcess.FreeAddress();
        var dir = Directory.CreateTempSubdirectory("refused-login-");
        var conf = Path.Combine(dir.FullName, "server.conf");
        await File.WriteAllTextAsync(conf, Config(listen, "right"));
        await using var server = await NatsServerProcess.StartAsync(bin, conf, listen);
        var lines = new ConcurrentQueue<string>();
        await using var connection = LastingConnection.Create(
            new NatsOpts
            {
                Url = "nats://" + listen,
                AuthOpts = new NatsAuthOpts { Username = "hub", Password = "right" },
                ReconnectWaitMin = TimeSpan.FromMilliseconds(100),
                ReconnectWaitMax = TimeSpan.FromMilliseconds(200),
            },
            "test",
            lines.Enqueue);
        await connection.ConnectAsync();

        await ReloadAsync(server, listen, "changed", reloads: 1);
        await Task.Delay(TimeSpan.FromSeconds(2)); // many refusals: the client gives up after two unless told not to
        var whileRefused = lines.ToArray();
        await ReloadAsync(server, listen, "right", reloads: 2);

        await UntilAsync(() => connection.ConnectionState == NatsConnectionState.Open);
        await connection.PingAsync();
        Assert.Contains(whileRefused, l => l.Contains("Authorization Violation", StringComparison.OrdinalIgnoreCase));
        Assert.InRange(whileRefused.Length, 1, 4); // said, not repeated for every try
        await UntilAsync(() => lines.Any(l => l.Contains("connected again", StringComparison.Ordinal)));
    }

    private static async Task ReloadAsync(NatsServerProcess server, string listen, string password, int reloads)
    {
        await File.WriteAllTextAsync(server.ConfigPath, Config(listen, password));
        using var kill = Process.Start("/bin/kill", ["-HUP", server.Pid.ToString(System.Globalization.CultureInfo.InvariantCulture)]);
        await kill.WaitForExitAsync();
        await UntilAsync(() => server.Log.Split("Reloaded server configuration").Length > reloads);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!done())
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    private static string Config(string listen, string password) => $$"""
        listen: "{{listen}}"
        authorization { users: [ { user: "hub", password: "{{password}}" } ] }
        """;
}
