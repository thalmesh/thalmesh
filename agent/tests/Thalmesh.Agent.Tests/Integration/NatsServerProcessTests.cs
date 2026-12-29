using NATS.Client.Core;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>A test server counts as started only when it is this server that listens, not another on its port.</summary>
[Collection("nats-servers")]
public sealed class NatsServerProcessTests
{
    [Fact]
    public async Task APortSomebodyElseHolds_IsAFailedStart_NotTheOtherServer()
    {
        using var other = await NatsServerProcess.StartAsync("other", (dir, port) => Config(port, "other"));
        var dir = NatsServerProcess.NewDir("late");
        var conf = Path.Combine(dir, "server.conf");
        await File.WriteAllTextAsync(conf, Config(other.Port, "late"));

        var failure = await Record.ExceptionAsync(async () =>
        {
            using var late = await NatsServerProcess.StartFileAsync(dir, other.Port, conf);
            await using var client = new NatsConnection(new NatsOpts { Url = late.Url, AuthOpts = new NatsAuthOpts { Username = "late", Password = "late" } });
            await client.ConnectAsync();
        });

        Assert.Contains("address already in use", Assert.IsType<InvalidOperationException>(failure).Message, StringComparison.Ordinal);
    }

    private static string Config(int port, string user) =>
        $$"""
        listen: "127.0.0.1:{{port}}"
        authorization { user: "{{user}}", password: "{{user}}" }
        """;
}
