using System.Security.Cryptography;
using Google.Protobuf;
using Thalmesh.Identity.Keys;
using Thalmesh.Identity.Roster;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Seal;

/// <summary>Seals envelopes (contracts 1.6, SPEC.md section 6).</summary>
public static class EnvelopeSealer
{
    /// <summary>The signature context of a Body (receiver rule 4).</summary>
    public const string BodyContext = "thalmesh.v1.SignedBody";

    /// <summary>The longest a Body may live: expiry at most sent_at + 7 days.</summary>
    public const long MaxLifeMs = 7L * 24 * 60 * 60 * 1000;

    /// <summary>
    /// Checks the Body against the sender rules, derives the routing header from it (schema 1, scope,
    /// envelope_id, once, expiry rounded up to the minute), and seals with fresh randoms that are cleared
    /// afterwards.
    /// </summary>
    /// <exception cref="SealRefusedException">
    /// The Body does not parse or breaks a sender rule (<see cref="SealRefusal.Sender"/>), or fits no size
    /// bucket (<see cref="SealRefusal.TooLarge"/>). It derives from <see cref="ArgumentException"/>.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// No recipient, a recipient whose epoch_key_id is not the id of its public key or whose key is not a
    /// P-256 point, or a signer whose signature is not 64 bytes r||s in range. A null argument throws
    /// <see cref="ArgumentNullException"/>, also an <see cref="ArgumentException"/>. Nothing else is thrown
    /// for bad input.
    /// </exception>
    public static Envelope Seal(SealInput input)
    {
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(input.Body);
        ArgumentNullException.ThrowIfNull(input.Recipients);
        ArgumentNullException.ThrowIfNull(input.Signer);
        CheckRecipients(input.Recipients);
        var header = HeaderFor(input.Body);
        var randoms = SealRandoms.Draw(input.Recipients.Count);
        try
        {
            return SealWith(input, header, randoms);
        }
        finally
        {
            randoms.Clear();
        }
    }

    /// <summary>
    /// Parses a serialized Body, checks the sender rules and returns the routing header for it (size_bucket
    /// is set by the seal). The rules: a 16-byte envelope_id, a valid scope token, sent_at set, and an
    /// expiry that is 0 (the 7-day default) or between sent_at and sent_at + 7 days and has a header form.
    /// </summary>
    /// <exception cref="SealRefusedException">
    /// The Body does not parse or breaks a sender rule (an <see cref="ArgumentException"/>); a null
    /// <paramref name="body"/> throws <see cref="ArgumentNullException"/>.
    /// </exception>
    public static RoutingHeader HeaderFor(byte[] body)
    {
        ArgumentNullException.ThrowIfNull(body);
        if (!StrictUtf8.TryParse(Body.Parser, body, WireSchemas.Body, out var parsed))
        {
            throw Refused("Body does not parse");
        }

        var expires = parsed.ExpiresAtUnixMs;
        var sent = parsed.SentAtUnixMs;
        var (headerExpiry, hasForm) = EnvelopeHeader.HeaderExpiry(expires);
        if (parsed.EnvelopeId.Length != 16 || !TokenRules.IsValidScope(parsed.Scope) || sent <= 0 || !hasForm)
        {
            throw Refused("envelope_id, scope, sent_at or expiry is not valid");
        }

        if (expires != 0 && (expires < sent || expires - sent > MaxLifeMs))
        {
            throw Refused("expiry is not within 7 days of sent_at");
        }

        return new RoutingHeader
        {
            SchemaMajor = 1,
            Scope = parsed.Scope,
            EnvelopeId = parsed.EnvelopeId,
            Once = parsed.Once,
            ExpiresAtUnixMs = headerExpiry,
        };
    }

    /// <summary>
    /// Signs the body (checked, low S), pads the SignedBody to exactly its bucket, sets header.size_bucket,
    /// encrypts with the header AAD and wraps the content key to every recipient. The header is used as
    /// given apart from the bucket: <see cref="Seal(SealInput)"/> derives it from the Body.
    /// </summary>
    internal static Envelope SealWith(SealInput input, RoutingHeader header, SealRandoms randoms)
    {
        var signature = SignBody(input);
        var (padded, bucket) = BodyPadding.Pad(new SignedBody
        {
            Body = ByteString.CopyFrom(input.Body),
            Signature = new Signature
            {
                Algorithm = SignatureAlgorithm.EcdsaP256Sha256,
                KeyId = ByteString.CopyFrom(input.Signer.PublicKey.KeyId.Span),
                Value = ByteString.CopyFrom(signature),
            },
        });
        try
        {
            var sized = header.Clone();
            sized.SizeBucket = bucket;
            return Encrypt(sized, padded, input.Recipients, randoms);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(padded);
        }
    }

    /// <summary>
    /// Builds the envelope for an already padded plaintext: AES-256-GCM under the content key with the
    /// header AAD, and one HPKE wrap per recipient. The vector tests use it to craft envelopes Seal would
    /// never make (wrong plaintext length, unknown algorithms).
    /// </summary>
    internal static Envelope Encrypt(RoutingHeader header, byte[] plaintext, IReadOnlyList<SealRecipient> recipients, SealRandoms randoms)
    {
        if (recipients.Count == 0
            || randoms.Ephemeral.Count != recipients.Count
            || randoms.ContentKey.Length != 32
            || randoms.Nonce.Length != AesGcmBox.NonceLength)
        {
            throw new ArgumentException("recipients and randoms do not match");
        }

        var aad = EnvelopeHeader.Aad(header);
        var payload = new SealedPayload
        {
            Suite = Suite.HpkeP256Sha256Aes256Gcm,
            Nonce = ByteString.CopyFrom(randoms.Nonce),
            Ciphertext = ByteString.CopyFrom(AesGcmBox.Seal(randoms.ContentKey, randoms.Nonce, plaintext, aad)),
        };
        for (var i = 0; i < recipients.Count; i++)
        {
            payload.Recipients.Add(Wrap(header.Scope, recipients[i], randoms.Ephemeral[i], aad, randoms.ContentKey));
        }

        return new Envelope { Header = header, Payload = payload };
    }

    /// <summary>A signer that returns DER, or r or s out of range, is a caller error: ArgumentException.</summary>
    private static byte[] SignBody(SealInput input)
    {
        var raw = input.Signer.Sign(BodyContext, input.Body);
        try
        {
            return SignatureForm.Normalize(raw);
        }
        catch (CryptographicException e)
        {
            throw new ArgumentException("the signer's signature is not 64 bytes r||s in range", nameof(input), e);
        }
    }

    private static void CheckRecipients(IReadOnlyList<SealRecipient> recipients)
    {
        if (recipients.Count == 0)
        {
            throw new ArgumentException("no recipient", nameof(recipients));
        }

        foreach (var recipient in recipients)
        {
            ArgumentNullException.ThrowIfNull(recipient);
            ArgumentNullException.ThrowIfNull(recipient.PublicKey);
            if (!P256.IsValidPoint(recipient.PublicKey))
            {
                throw new ArgumentException("recipient key is not a P-256 point", nameof(recipients));
            }

            if (!KeyId.ForEpochKey(recipient.PublicKey).Equals(recipient.EpochKeyId))
            {
                throw new ArgumentException("recipient epoch_key_id does not match its public key", nameof(recipients));
            }
        }
    }

    private static SealRefusedException Refused(string message) => new(SealRefusal.Sender, message);

    private static RecipientWrap Wrap(string scope, SealRecipient recipient, byte[] ephemeral, byte[] aad, byte[] contentKey)
    {
        CheckRecipients([recipient]);
        var info = EnvelopeHeader.WrapInfo(scope, recipient.EpochKeyId.Span);
        var (enc, wrapped) = HpkeP256.Seal(recipient.PublicKey, ephemeral, info, aad, contentKey);
        return new RecipientWrap
        {
            EpochKeyId = ByteString.CopyFrom(recipient.EpochKeyId.Span),
            Enc = ByteString.CopyFrom(enc),
            WrappedKey = ByteString.CopyFrom(wrapped),
        };
    }
}
