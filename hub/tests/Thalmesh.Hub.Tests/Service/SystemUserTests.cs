using System.Text;
using NATS.Client.Core;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Service;

/// <summary>The hub service's system user may list and kick leaf links and nothing else (contract 3.3).</summary>
public sealed class SystemUserTests
{
    [Fact]
    public async Task OnlyLeafzAndKickAreAnswered()
    {
        await using var s = await LoopbackScope.RequireAsync();
        await s.System.ConnectAsync();
        var server = s.System.ServerInfo!.Id;
        var leafz = await s.System.RequestAsync<byte[], byte[]>($"$SYS.REQ.SERVER.{server}.LEAFZ", Encoding.UTF8.GetBytes("{}"));
        Assert.Contains("\"leafs\"", Encoding.UTF8.GetString(leafz.Data!), StringComparison.Ordinal);

        var violations = new System.Collections.Concurrent.ConcurrentQueue<string>();
        s.System.ServerError += (_, e) =>
        {
            violations.Enqueue(e.Error);
            return ValueTask.CompletedTask;
        };
        foreach (var what in new[] { "VARZ", "CONNZ", "RELOAD" })
        {
            await Assert.ThrowsAnyAsync<Exception>(async () => await s.System.RequestAsync<byte[], byte[]>(
                $"$SYS.REQ.SERVER.{server}.{what}", [], replyOpts: new NatsSubOpts { Timeout = TimeSpan.FromSeconds(1) }));
        }

        Assert.Contains(violations, v => v.Contains("VARZ", StringComparison.Ordinal));
        Assert.Contains(violations, v => v.Contains("CONNZ", StringComparison.Ordinal));
    }
}
