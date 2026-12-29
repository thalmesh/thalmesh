namespace Thalmesh.Agent.Nats;

/// <summary>
/// An extra local request handler: its subject, the reply prefix a request must use (the one client allowed to
/// subscribe under it, e.g. "_INBOX_hub."), and the handler from request bytes to reply bytes.
/// </summary>
public sealed record LocalHandler(string Subject, string ReplyPrefix, Func<byte[], CancellationToken, Task<byte[]>> Handle);
