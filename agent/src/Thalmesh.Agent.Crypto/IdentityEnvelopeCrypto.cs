using Google.Protobuf;
using Thalmesh.Agent.Identity;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Seal;
using Thalmesh.Messaging.V1;
using IdSealInput = Thalmesh.Identity.Seal.SealInput;
using SealInput = Thalmesh.Agent.Identity.SealInput;

namespace Thalmesh.Agent.Crypto;

/// <summary>
/// The agent's seal and open through step 3's identity library (contracts 1.6): HPKE to the recipient's epoch key,
/// the Body signed with this node's identity key of the scope, padding to the bucket. Open runs receiver rules 1-6
/// against the scope's verified roster and the node's own epoch keys of that scope.
/// </summary>
public sealed class IdentityEnvelopeCrypto(IdentityRosters rosters, IReadOnlyDictionary<string, ScopeKeys> keys) : IEnvelopeCrypto
{
    /// <inheritdoc/>
    public Envelope Seal(SealInput input)
    {
        if (!keys.TryGetValue(input.Scope, out var own))
        {
            throw new InvalidOperationException("no identity key for scope " + input.Scope);
        }

        var recipients = input.Recipients.Select(r => new SealRecipient(ToKeyId(r.KeyId), r.PublicKey)).ToList();
        try
        {
            return EnvelopeSealer.Seal(new IdSealInput(input.Body, recipients, own.Signer));
        }
        catch (SealRefusedException e) when (e.Reason == SealRefusal.TooLarge)
        {
            throw new SealTooLargeException("too large: " + e.Message, e);
        }
        catch (SealRefusedException e)
        {
            // A sender rule: the library throws this as an ArgumentException in newer versions; the same either way.
            throw new ArgumentException(e.Message, e);
        }
    }

    /// <inheritdoc/>
    public OpenResult Open(Envelope envelope, string scope)
    {
        var roster = rosters.Verified(scope);
        if (roster is null || !keys.TryGetValue(scope, out var own))
        {
            return OpenResult.Rejected("not enrolled in scope");
        }

        try
        {
            var opened = EnvelopeOpener.Open(envelope, own.EpochKeys, roster);
            return new OpenResult(opened.Body, opened.SignerNode, opened.SignerKeyId.ToString(), string.Empty);
        }
        catch (ReceiverRuleException e)
        {
            return OpenResult.Rejected("rule " + e.Rule);
        }
        catch (InvalidProtocolBufferException)
        {
            return OpenResult.Rejected("malformed");
        }
    }

    private static KeyId ToKeyId(byte[] bytes) =>
        KeyId.TryFromBytes(bytes, out var id) ? id : throw new ArgumentException("epoch key id is not 16 bytes");
}
