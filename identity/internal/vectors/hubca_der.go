package vectors

import (
	"bytes"
	"crypto/ecdh"
	"crypto/ed25519"
	"crypto/elliptic"
	"crypto/sha256"
	"crypto/sha512"
	"encoding/hex"
	"math/big"
)

// The DER tags the hub CA cases use.
const (
	tagBoolean         = 0x01
	tagInteger         = 0x02
	tagBitString       = 0x03
	tagOctetString     = 0x04
	tagUTF8String      = 0x0c
	tagUTCTime         = 0x17
	tagGeneralizedTime = 0x18
	tagSequence        = 0x30
	tagSet             = 0x31
)

// Object identifiers as whole DER elements.
var (
	oidCommonName       = []byte{0x06, 0x03, 0x55, 0x04, 0x03}
	oidKeyUsage         = []byte{0x06, 0x03, 0x55, 0x1d, 0x0f}
	oidBasicConstraints = []byte{0x06, 0x03, 0x55, 0x1d, 0x13}
	oidECPublicKey      = []byte{0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x02, 0x01}
	oidPrimeField       = []byte{0x06, 0x07, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x01, 0x01}
	oidP256             = []byte{0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x03, 0x01, 0x07}
	oidP384             = []byte{0x06, 0x05, 0x2b, 0x81, 0x04, 0x00, 0x22}
	oidSecp256k1        = []byte{0x06, 0x05, 0x2b, 0x81, 0x04, 0x00, 0x0a}
	oidECDSAWithSHA256  = []byte{0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x04, 0x03, 0x02}
	oidECDSAWithSHA384  = []byte{0x06, 0x08, 0x2a, 0x86, 0x48, 0xce, 0x3d, 0x04, 0x03, 0x03}
	oidRSA              = []byte{0x06, 0x09, 0x2a, 0x86, 0x48, 0x86, 0xf7, 0x0d, 0x01, 0x01, 0x01}
	oidEd25519          = []byte{0x06, 0x03, 0x2b, 0x65, 0x70}

	oidSubjectKeyID        = []byte{0x06, 0x03, 0x55, 0x1d, 0x0e}
	oidNameConstraints     = []byte{0x06, 0x03, 0x55, 0x1d, 0x1e}
	oidCertificatePolicies = []byte{0x06, 0x03, 0x55, 0x1d, 0x20}
	oidAnyPolicy           = []byte{0x06, 0x04, 0x55, 0x1d, 0x20, 0x00}
	oidAuthorityKeyID      = []byte{0x06, 0x03, 0x55, 0x1d, 0x23}
	oidAuthorityInfoAccess = []byte{0x06, 0x08, 0x2b, 0x06, 0x01, 0x05, 0x05, 0x07, 0x01, 0x01}
	oidOCSP                = []byte{0x06, 0x08, 0x2b, 0x06, 0x01, 0x05, 0x05, 0x07, 0x30, 0x01}
)

// Extension values and their parts.
var (
	derTrue          = tlv(tagBoolean, []byte{0xff})
	bcCA             = seq(derTrue)
	bcNoCA           = seq()
	bcPathLength     = seq(derTrue, tlv(tagInteger, []byte{0x00}))
	keyUsageCertSign = tlv(tagBitString, []byte{0x01, 0x06})
	derNull          = []byte{0x05, 0x00}

	subjectKeyID        = tlv(tagOctetString, make([]byte, 20))
	authorityKeyID      = seq(tlv(0x80, make([]byte, 20)))
	authorityInfoAccess = seq(seq(oidOCSP, tlv(0x86, []byte("http://ocsp.invalid"))))
	nameConstraints     = seq(tlv(0xa0, seq(tlv(0x82, []byte("example.net")))))
	anyPolicy           = seq(seq(oidAnyPolicy))
)

// caCert is a certificate as its DER parts, so a case can break one of them.
type caCert struct {
	version, serial, algorithm, outerAlgorithm, issuer, key []byte
	extensions                                              [][]byte
}

// newCACert is a good CA: version 3, P-256, basicConstraints cA TRUE.
func newCACert() caCert {
	algorithm := seq(oidECDSAWithSHA256)
	return caCert{
		version: version(2), serial: tlv(tagInteger, []byte{0x01}), algorithm: algorithm, outerAlgorithm: algorithm,
		issuer: name(tlv(tagUTF8String, []byte("test hub CA"))), key: ecKey(oidP256, p256Point()),
		extensions: [][]byte{extension(oidBasicConstraints, bcCA)},
	}
}

func (c caCert) der() []byte {
	validity := seq(tlv(tagUTCTime, []byte("261229000000Z")), tlv(tagGeneralizedTime, []byte("21261205000000Z")))
	subject := name(tlv(tagUTF8String, []byte("test hub CA")))
	tbs := [][]byte{c.version, c.serial, c.algorithm, c.issuer, validity, subject, c.key}
	if len(c.extensions) > 0 {
		tbs = append(tbs, tlv(0xa3, seq(c.extensions...)))
	}
	one := tlv(tagInteger, []byte{0x01})
	return seq(seq(tbs...), c.outerAlgorithm, bitString(seq(one, one)))
}

// tlv is one DER element with the shortest length form.
func tlv(tag byte, parts ...[]byte) []byte {
	value := bytes.Join(parts, nil)
	n := len(value)
	head := []byte{tag, byte(n)}
	if n >= 0x80 {
		size := big.NewInt(int64(n)).Bytes()
		head = append([]byte{tag, 0x80 | byte(len(size))}, size...)
	}
	return append(head, value...)
}

func seq(parts ...[]byte) []byte { return tlv(tagSequence, parts...) }

func bitString(b []byte) []byte { return tlv(tagBitString, []byte{0x00}, b) }

func version(v byte) []byte { return tlv(0xa0, tlv(tagInteger, []byte{v})) }

// name is a Name with one common name, whose value is a whole element.
func name(value []byte) []byte { return seq(tlv(tagSet, seq(oidCommonName, value))) }

// extension is a critical extension.
func extension(oid, value []byte) []byte { return seq(oid, derTrue, tlv(tagOctetString, value)) }

// plainExtension is an extension that is not critical.
func plainExtension(oid, value []byte) []byte { return seq(oid, tlv(tagOctetString, value)) }

func ecKey(params, point []byte) []byte { return seq(seq(oidECPublicKey, params), bitString(point)) }

func p256Point() []byte { return point(ecdh.P256(), scalar("hub ca")) }

// secp256k1Point is that curve's base point.
func secp256k1Point() []byte {
	return unhex("0479be667ef9dcbbac55a06295ce870b07029bfcdb2dce28d959f2815b16f81798" +
		"483ada7726a3c4655da4fbfc0e1108a8fd17b448a68554199c47d08ffb10d4b8")
}

func ed25519Key(params []byte, size int) []byte {
	public := ed25519.NewKeyFromSeed(scalar("hub ca")).Public().(ed25519.PublicKey)
	return seq(seq(oidEd25519, params), bitString(public[:size]))
}

func unhex(s string) []byte {
	b, err := hex.DecodeString(s)
	if err != nil {
		panic(err)
	}
	return b
}

func p384Key() []byte {
	s := sha512.Sum384([]byte("thalmesh identity vector key hub ca"))
	return ecKey(oidP384, point(ecdh.P384(), s[:]))
}

func point(curve ecdh.Curve, scalar []byte) []byte {
	k, err := curve.NewPrivateKey(scalar)
	if err != nil {
		panic(err)
	}
	return k.PublicKey().Bytes()
}

// rsaKey is a 2048-bit RSA key whose modulus is only a number of that size:
// the readers look at the encoding, not at the factors.
func rsaKey(params []byte) []byte {
	modulus := []byte{0x00}
	for i := range byte(8) {
		h := sha256.Sum256([]byte{'r', 's', 'a', i})
		modulus = append(modulus, h[:]...)
	}
	modulus[1] |= 0x80
	modulus[256] |= 0x01
	key := seq(tlv(tagInteger, modulus), tlv(tagInteger, []byte{0x01, 0x00, 0x01}))
	return seq(seq(oidRSA, params), bitString(key))
}

// explicitP256 is the curve P-256 written out as ECParameters.
func explicitP256() []byte {
	p := elliptic.P256().Params()
	a := new(big.Int).Sub(p.P, big.NewInt(3))
	field := func(v *big.Int) []byte { return v.FillBytes(make([]byte, 32)) }
	one := tlv(tagInteger, []byte{0x01})
	return seq(
		one,
		seq(oidPrimeField, tlv(tagInteger, []byte{0x00}, field(p.P))),
		seq(tlv(tagOctetString, field(a)), tlv(tagOctetString, field(p.B))),
		tlv(tagOctetString, []byte{0x04}, field(p.Gx), field(p.Gy)),
		tlv(tagInteger, []byte{0x00}, field(p.N)),
		one,
	)
}
