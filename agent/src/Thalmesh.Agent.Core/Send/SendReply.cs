namespace Thalmesh.Agent.Send;

/// <summary>The answer to a local send request; mirrors thalmesh.local.v1.SendResult.</summary>
public sealed record SendReply(byte[] EnvelopeId, ulong Seq, SendState State, string Reason)
{
    /// <summary>A refusal with its reason.</summary>
    public static SendReply Reject(string reason) => new([], 0, SendState.Rejected, reason);
}
