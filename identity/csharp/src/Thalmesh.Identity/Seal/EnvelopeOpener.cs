using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>Opens envelopes (SPEC.md section 6): receiver rules 1 and 3-6 of envelope.proto.</summary>
public static class EnvelopeOpener
{
    /// <summary>
    /// Runs receiver rules 1-6 and throws <see cref="ReceiverRuleException"/> naming the rule an envelope
    /// breaks. Checking Body.destination against the subject is the caller's, as are rules 7-10.
    /// <paramref name="roster"/> must be the roster of the header's scope.
    /// </summary>
    public static OpenedEnvelope Open(Envelope envelope, IEpochKeys keys, ScopeRoster roster)
    {
        var header = envelope.Header ?? new RoutingHeader();
        if (header.SchemaMajor != 1)
        {
            throw new ReceiverRuleException(1, "schema_major is not 1");
        }

        if (header.Scope != roster.Scope)
        {
            throw new ReceiverRuleException(2, "header scope is not the roster's");
        }

        CheckInputs(envelope, header);
        var plain = Decrypt(envelope, keys);
        SignedBody signed;
        try
        {
            signed = SignedBody.Parser.ParseFrom(plain);
        }
        catch (InvalidProtocolBufferException)
        {
            throw new ReceiverRuleException(3, "SignedBody does not parse");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(plain);
        }

        var signer = CheckSignature(signed, roster);
        if (!StrictUtf8.TryParse(Body.Parser, signed.Body, WireSchemas.Body, out var body))
        {
            throw new ReceiverRuleException(5, "Body does not parse");
        }

        if (body.Node != signer.Record.NodeId)
        {
            throw new ReceiverRuleException(5, "signer is not Body.node");
        }

        CheckHeaderBinding(header, body);
        return new OpenedEnvelope(body, signed.Body.ToByteArray(), signer.Record.NodeId, signer.KeyId);
    }

    /// <summary>
    /// The parts of rule 3 that need no crypto, before any is done: a known suite and size bucket, a 12-byte
    /// nonce, and header fields the AAD can bind (a scope token, a 16-byte envelope_id).
    /// </summary>
    private static void CheckInputs(Envelope envelope, RoutingHeader header)
    {
        var payload = envelope.Payload ?? new SealedPayload();
        if (payload.Suite != Suite.HpkeP256Sha256Aes256Gcm)
        {
            throw new ReceiverRuleException(3, "unknown suite");
        }

        if (SizeBuckets.SizeOf(header.SizeBucket) == 0)
        {
            throw new ReceiverRuleException(3, "unknown size bucket");
        }

        if (payload.Nonce.Length != AesGcmBox.NonceLength)
        {
            throw new ReceiverRuleException(3, "nonce is not 12 bytes");
        }

        try
        {
            EnvelopeHeader.Aad(header);
        }
        catch (ArgumentException e)
        {
            throw new ReceiverRuleException(3, e.Message);
        }
    }

    /// <summary>The rest of rule 3: a wrap for one of our keys that opens, a ciphertext that opens, and a plaintext of exactly the header's bucket size.</summary>
    private static byte[] Decrypt(Envelope envelope, IEpochKeys keys)
    {
        var header = envelope.Header!;
        var payload = envelope.Payload!;
        var aad = EnvelopeHeader.Aad(header);
        foreach (var wrap in payload.Recipients)
        {
            if (KeyId.TryFromBytes(wrap.EpochKeyId.Span, out var id) && keys.TryGet(id, out var key))
            {
                return OpenWith(key, wrap, header, aad, payload);
            }
        }

        throw new ReceiverRuleException(3, "no wrap for a key we hold");
    }

    private static byte[] OpenWith(Epoch.EpochKeyPair key, RecipientWrap wrap, RoutingHeader header, byte[] aad, SealedPayload payload)
    {
        byte[] contentKey;
        var scalar = key.Scalar();
        try
        {
            var info = EnvelopeHeader.WrapInfo(header.Scope, wrap.EpochKeyId.Span);
            contentKey = HpkeP256.Open(wrap.Enc.ToByteArray(), scalar, info, aad, wrap.WrappedKey.ToByteArray());
        }
        catch (Exception e) when (e is CryptographicException or ArgumentException)
        {
            throw new ReceiverRuleException(3, "wrap does not open");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(scalar);
        }

        try
        {
            return OpenPayload(contentKey, header, aad, payload);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(contentKey);
        }
    }

    private static byte[] OpenPayload(byte[] contentKey, RoutingHeader header, byte[] aad, SealedPayload payload)
    {
        if (contentKey.Length != 32)
        {
            throw new ReceiverRuleException(3, "wrap does not open");
        }

        byte[] plain;
        try
        {
            plain = AesGcmBox.Open(contentKey, payload.Nonce.ToByteArray(), payload.Ciphertext.ToByteArray(), aad);
        }
        catch (CryptographicException)
        {
            throw new ReceiverRuleException(3, "ciphertext does not open");
        }

        if (plain.Length != SizeBuckets.SizeOf(header.SizeBucket))
        {
            CryptographicOperations.ZeroMemory(plain);
            throw new ReceiverRuleException(3, "plaintext is not exactly its size bucket");
        }

        return plain;
    }

    /// <summary>Rule 4; returns the signer's node.</summary>
    private static NodeView CheckSignature(SignedBody signed, ScopeRoster roster)
    {
        var signature = signed.Signature ?? new Signature();
        if (signature.Algorithm != SignatureAlgorithm.EcdsaP256Sha256)
        {
            throw new ReceiverRuleException(4, "unknown signature algorithm");
        }

        if (!KeyId.TryFromBytes(signature.KeyId.Span, out var id))
        {
            throw new ReceiverRuleException(4, "bad key id");
        }

        if (!roster.TryGetByKeyId(id, out var node))
        {
            throw new ReceiverRuleException(4, "signer is not an enrolled, unrevoked node");
        }

        if (!node.PublicKey.Verify(EnvelopeSealer.BodyContext, signed.Body.Span, signature.Value.Span))
        {
            throw new ReceiverRuleException(4, "signature does not verify");
        }

        return node;
    }

    /// <summary>The header half of rule 6.</summary>
    private static void CheckHeaderBinding(RoutingHeader header, Body body)
    {
        if (!body.EnvelopeId.Span.SequenceEqual(header.EnvelopeId.Span))
        {
            throw new ReceiverRuleException(6, "envelope_id differs from the header's");
        }

        if (body.Scope != header.Scope || body.Once != header.Once)
        {
            throw new ReceiverRuleException(6, "scope or once differs from the header's");
        }

        var (expiry, hasForm) = EnvelopeHeader.HeaderExpiry(body.ExpiresAtUnixMs);
        if (!hasForm || expiry != header.ExpiresAtUnixMs)
        {
            throw new ReceiverRuleException(6, "header expiry is not the body's rounded up to the minute");
        }
    }
}
