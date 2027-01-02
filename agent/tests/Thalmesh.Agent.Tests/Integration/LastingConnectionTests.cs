using System.Collections.Concurrent;
using NATS.Client.Core;
using Thalmesh.Agent.Host;

namespace Thalmesh.Agent.Tests.Integration;

[Collection("nats-servers")]
public sealed class LastingConnectionTests
{
    [Fact]
    public async Task ALoginRefusedForAWhile_IsRetriedUntilItIsTaken_AndSaidInTheLog()
    {
        using var server = await NatsServerProcess.StartAsync("refused", (_, port) => Config(port, "right"));
        var lines = new ConcurrentQueue<string>();
        await using var connection = LastingConnection.Create(
            new NatsOpts
            {
                Url = server.Url,
                AuthOpts = new NatsAuthOpts { Username = "agent", Password = "right" },
                ReconnectWaitMin = TimeSpan.FromMilliseconds(100),
                ReconnectWaitMax = TimeSpan.FromMilliseconds(200),
            },
            "test",
            lines.Enqueue);
        await connection.ConnectAsync();

        await ReloadAsync(server, "changed", reloads: 1);
        await Task.Delay(TimeSpan.FromSeconds(2)); // many refusals: the client gives up after two unless told not to
        var whileRefused = lines.ToArray();
        await ReloadAsync(server, "right", reloads: 2);

        await UntilAsync(() => connection.ConnectionState == NatsConnectionState.Open);
        await connection.PingAsync();
        Assert.Contains(whileRefused, l => l.Contains("Authorization Violation", StringComparison.OrdinalIgnoreCase));
        Assert.InRange(whileRefused.Length, 1, 4); // said, not repeated for every try
        await UntilAsync(() => lines.Any(l => l.Contains("connected again", StringComparison.Ordinal)));
    }

    private static async Task ReloadAsync(NatsServerProcess server, string password, int reloads)
    {
        await File.WriteAllTextAsync(server.Conf, Config(server.Port, password));
        server.Reload();
        await UntilAsync(() => server.Reloads() >= reloads);
    }

    private static async Task UntilAsync(Func<bool> done)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        while (!done())
        {
            await Task.Delay(20, deadline.Token);
        }
    }

    private static string Config(int port, string password) => $$"""
        listen: "127.0.0.1:{{port}}"
        authorization { users: [ { user: "agent", password: "{{password}}" } ] }
        """;
}
