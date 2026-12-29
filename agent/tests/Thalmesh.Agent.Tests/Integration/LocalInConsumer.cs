using NATS.Client.Core;
using NATS.Client.JetStream;
using NATS.Client.JetStream.Models;

namespace Thalmesh.Agent.Tests.Integration;

/// <summary>
/// Creates a host's consumer on a node's LOCAL_IN. A node server that has just started, or an agent that has just
/// started on it, may not answer JetStream yet ("no responders"), or not have created LOCAL_IN yet (stream not
/// found); both are retried until the token or a 30 s limit ends.
/// </summary>
internal static class LocalInConsumer
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    public static async Task<INatsJSConsumer> CreateAsync(NatsJSContext js, ConsumerConfig config, CancellationToken ct = default)
    {
        var deadline = DateTime.UtcNow + Limit;
        while (true)
        {
            try
            {
                return await js.CreateOrUpdateConsumerAsync("LOCAL_IN", config, ct);
            }
            catch (Exception e) when (DateTime.UtcNow < deadline && IsNotReadyYet(e))
            {
                await Task.Delay(200, ct);
            }
        }
    }

    private static bool IsNotReadyYet(Exception e) =>
        e is NatsNoRespondersException || e is NatsJSApiException { Error.Code: 404 };
}
