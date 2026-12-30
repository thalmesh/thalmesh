namespace Thalmesh.Agent.Receive;

/// <summary>Hands a verified Body to local handlers: stream LOCAL_IN, subject local.v1.in.{scope}.{kind}.</summary>
public interface ILocalDelivery
{
    /// <summary>
    /// Publishes with Msg-Id "&lt;scope&gt;.&lt;sender node&gt;.&lt;hex envelope_id&gt;"; false when LOCAL_IN did not store it.
    /// signerKeyId is the key that signed the Body; empty when it is not known.
    /// </summary>
    Task<bool> DeliverAsync(string scope, string kind, string senderNode, string signerKeyId, string idHex, byte[] body, CancellationToken ct);
}
