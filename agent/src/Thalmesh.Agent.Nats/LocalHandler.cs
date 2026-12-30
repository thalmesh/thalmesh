namespace Thalmesh.Agent.Nats;

/// <summary>
/// An extra local request handler: its subject (it may hold wildcards), the reply prefix a request must use ("_INBOX_",
/// or the inbox of the one client allowed to ask, e.g. "_INBOX_hub."), and the handler from the request's subject and
/// bytes to reply bytes. With Ready, the subject is served only after that task completed.
/// </summary>
public sealed record LocalHandler(string Subject, string ReplyPrefix, Func<string, byte[], CancellationToken, Task<byte[]>> Handle, Func<CancellationToken, Task>? Ready = null);
