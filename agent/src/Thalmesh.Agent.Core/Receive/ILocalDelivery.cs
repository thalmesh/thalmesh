namespace Thalmesh.Agent.Receive;

/// <summary>Hands a verified Body to local handlers: stream LOCAL_IN, subject local.v1.in.{scope}.{kind}.</summary>
public interface ILocalDelivery
{
    /// <summary>Publishes with Msg-Id "&lt;sender node&gt;.&lt;hex envelope_id&gt;"; false when LOCAL_IN did not store it.</summary>
    Task<bool> DeliverAsync(string scope, string kind, string senderNode, string idHex, byte[] body, CancellationToken ct);
}
