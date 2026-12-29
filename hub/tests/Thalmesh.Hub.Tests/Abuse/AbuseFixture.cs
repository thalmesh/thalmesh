using NATS.Client.JetStream;
using Thalmesh.Hub.Config;
using Thalmesh.Hub.Mail;
using Thalmesh.Hub.Roster;
using Thalmesh.Hub.Tests.Nats;

namespace Thalmesh.Hub.Tests.Abuse;

/// <summary>
/// A hub with two nodes, an app, and ROSTER and LEASE seeded with one record each, for the abuse tests. A missing
/// nats-server fails these tests; they never skip.
/// </summary>
internal static class AbuseFixture
{
    public const string Victim = "node-v";

    public static async Task<LoopbackScope> StartAsync()
    {
        var s = await LoopbackScope.RequireAsync(
            ("node-n", DeviceKind.Node, []),
            (Victim, DeviceKind.Node, ["assistant"]),
            ("app-1", DeviceKind.App, []));
        var state = new NatsJSContext(s.State);
        (await state.PublishAsync("$KV.ROSTER.revoked.00112233445566778899aabbccddeeff", new byte[] { 1 })).EnsureSuccess();
        (await state.PublishAsync("$KV.LEASE.role.assistant", new byte[] { 2 })).EnsureSuccess();
        (await new NatsJSContext(s.Service).PublishAsync(
            MailNames.MailboxSubject(LoopbackScope.Scope, s.Mailboxes[Victim]),
            new byte[] { 3 })).EnsureSuccess();
        return s;
    }

    /// <summary>Message counts of ROSTER, LEASE and MAIL, to show nothing was wiped or written.</summary>
    public static async Task<(ulong Roster, ulong Lease, ulong Mail)> CountsAsync(LoopbackScope s)
    {
        var state = new NatsJSContext(s.State);
        var roster = await state.GetStreamAsync("KV_" + HubBuckets.Roster);
        var lease = await state.GetStreamAsync("KV_" + HubBuckets.Lease);
        var mail = await new NatsJSContext(s.Service).GetStreamAsync(MailNames.Stream);
        return ((ulong)roster.Info.State.Messages, (ulong)lease.Info.State.Messages, (ulong)mail.Info.State.Messages);
    }

    /// <summary>The names of the scope account's streams with their subjects.</summary>
    public static async Task<List<string>> ScopeStreamSubjectsAsync(LoopbackScope s)
    {
        var js = new NatsJSContext(s.Service);
        var subjects = new List<string>();
        await foreach (var name in js.ListStreamNamesAsync())
        {
            var st = await js.GetStreamAsync(name);
            subjects.AddRange(st.Info.Config.Subjects ?? []);
        }

        return subjects;
    }
}
