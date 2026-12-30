using System.Formats.Asn1;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace Thalmesh.Identity.Pairing;

/// <summary>
/// Whether a DER certificate counts as a hub CA. Go's x509.ParseCertificate and the Swift reader refuse much that .NET
/// loads, and a device must not refuse what the approver signed, so their rules are checked here. The shared cases are
/// in identity/testdata/hubca; what only Go checks is listed in identity/SPEC.md, section 7.
/// </summary>
internal static class HubCaCertificate
{
    // Deeper than any certificate nests; it bounds the recursion.
    private const int MaxDepth = 16;

    private const string EcPublicKey = "1.2.840.10045.2.1";

    private const string Rsa = "1.2.840.113549.1.1.1";

    private const string Ed25519 = "1.3.101.112";

    private const string BasicConstraints = "2.5.29.19";

    // Subject and authority key identifier and authority information access: RFC 5280 forbids them to be critical.
    private static readonly string[] neverCritical = ["2.5.29.14", "2.5.29.35", "1.3.6.1.5.5.7.1.1"];

    /// <summary>
    /// True for a version 3 certificate in strict DER with nothing after it, no extension twice, basicConstraints with
    /// cA TRUE and, for an EC key, a named curve.
    /// </summary>
    public static bool IsCa(byte[] der)
    {
        try
        {
            CheckEncoding(new AsnReader(der, AsnEncodingRules.DER), 0);
            if (!FieldsOk(der))
            {
                return false;
            }

            using var cert = X509CertificateLoader.LoadCertificate(der);
            var oids = cert.Extensions.Select(e => e.Oid?.Value).ToList();
            return cert.Version == 3
                && oids.Distinct().Count() == oids.Count
                && !cert.Extensions.Any(e => e.Critical && neverCritical.Contains(e.Oid?.Value))
                && cert.Extensions.Any(e => e.Oid?.Value == BasicConstraints && SaysCa(e.RawData));
        }
        catch (Exception e) when (e is CryptographicException or AsnContentException)
        {
            return false;
        }
    }

    // Reads every element, so that a length or integer that is not minimal, a boolean other than 00 or FF and a tag of
    // more than one byte are found wherever they are.
    private static void CheckEncoding(AsnReader reader, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new AsnContentException("nested too deep");
        }

        while (reader.HasData)
        {
            var tag = reader.PeekTag();
            if (tag.TagValue >= 31)
            {
                throw new AsnContentException("a tag of more than one byte");
            }

            if (tag == Asn1Tag.Integer)
            {
                reader.ReadIntegerBytes();
            }
            else if (tag == Asn1Tag.Boolean)
            {
                reader.ReadBoolean();
            }
            else
            {
                if (tag.IsConstructed)
                {
                    CheckEncoding(new AsnReader(reader.PeekContentBytes(), AsnEncodingRules.DER), depth + 1);
                }

                reader.ReadEncodedValue();
            }
        }
    }

    // One certificate and nothing after it, a serial that is not negative, the same signature algorithm inside and
    // outside, and a usable key. A certificate without the version field fails here; it is not version 3.
    private static bool FieldsOk(byte[] der)
    {
        var outer = new AsnReader(der, AsnEncodingRules.DER);
        var certificate = outer.ReadSequence();
        outer.ThrowIfNotEmpty();
        var tbs = certificate.ReadSequence();
        var outerAlgorithm = certificate.ReadEncodedValue();
        tbs.ReadSequence(new Asn1Tag(TagClass.ContextSpecific, 0, isConstructed: true));
        if (tbs.ReadIntegerBytes().Span[0] >= 0x80 || !tbs.ReadEncodedValue().Span.SequenceEqual(outerAlgorithm.Span))
        {
            return false;
        }

        tbs.ReadSequence(); // issuer
        tbs.ReadSequence(); // validity
        tbs.ReadSequence(); // subject
        return KeyOk(tbs.ReadSequence());
    }

    // An RSA key has NULL parameters, an Ed25519 key none and 32 bytes.
    private static bool KeyOk(AsnReader keyInfo)
    {
        var algorithm = keyInfo.ReadSequence();
        var oid = algorithm.ReadObjectIdentifier();
        var key = keyInfo.ReadBitString(out var unusedBits);
        switch (oid)
        {
            case EcPublicKey:
                return unusedBits == 0 && EcKeyOk(algorithm, key);
            case Rsa:
                algorithm.ReadNull();
                return true;
            case Ed25519:
                return !algorithm.HasData && key.Length == 32;
            default:
                return true;
        }
    }

    // An EC key names its curve, one Go knows, and has an uncompressed point of that curve's size.
    private static bool EcKeyOk(AsnReader algorithm, byte[] point)
    {
        var pointSize = algorithm.ReadObjectIdentifier() switch
        {
            "1.3.132.0.33" => 57, // P-224
            "1.2.840.10045.3.1.7" => 65, // P-256
            "1.3.132.0.34" => 97, // P-384
            "1.3.132.0.35" => 133, // P-521
            _ => 0,
        };
        return pointSize > 0 && point.Length == pointSize && point[0] == 0x04;
    }

    private static bool SaysCa(byte[] value)
    {
        var reader = new AsnReader(value, AsnEncodingRules.DER);
        var constraints = reader.ReadSequence();
        reader.ThrowIfNotEmpty();
        if (!constraints.HasData || !constraints.ReadBoolean())
        {
            return false;
        }

        if (constraints.HasData && constraints.ReadIntegerBytes().Span[0] >= 0x80)
        {
            return false;
        }

        constraints.ThrowIfNotEmpty();
        return true;
    }
}
