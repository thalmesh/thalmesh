namespace Thalmesh.Agent.Nats;

/// <summary>Where the agent reports what went wrong in a loop.</summary>
public interface IAgentLog
{
    /// <summary>A loop failed and will retry after the given wait.</summary>
    void LoopFailed(string loop, Exception error, TimeSpan retryIn);

    /// <summary>A loop or a part of one that failed works again.</summary>
    void Recovered(string loop);

    /// <summary>A local request was refused without an answer (reason, e.g. a reply subject outside _INBOX_).</summary>
    void Refused(string what);

    /// <summary>An expected event worth a line, not a failure (e.g. a pull lost with the link after a sleep).</summary>
    void Info(string what);
}
