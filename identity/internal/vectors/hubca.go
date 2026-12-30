package vectors

import (
	"bytes"
	"crypto/x509"
)

// HubCAFile is testdata/hubca/hubca.json: which certificates count as a hub
// CA (contracts 1.7 step 6). A bundle's approver and every device must decide
// alike, or a device refuses a bundle that was signed in good faith.
type HubCAFile struct {
	Description string      `json:"description"`
	Cases       []HubCACase `json:"cases"`
}

// HubCACase is one DER certificate and whether it is accepted as a hub CA.
type HubCACase struct {
	Name   string `json:"name"`
	DER    string `json:"der"`
	Accept bool   `json:"accept"`
}

// HubCAVectors builds the cases and checks each verdict against Go's own
// x509 parser. The signatures are fillers: no reader checks a root's own.
func HubCAVectors() HubCAFile {
	f := HubCAFile{Description: "hub CA certificates as DER, with a filler signature: accept says whether the readers take each one as a CA. A refused case has exactly the one defect its name says."}
	add := func(name string, accept bool, der []byte) {
		c, err := x509.ParseCertificate(der)
		if (err == nil && c.IsCA) != accept {
			panic("vectors: hub CA case " + name + " is not decided as expected")
		}
		f.Cases = append(f.Cases, HubCACase{Name: name, DER: Hex(der), Accept: accept})
	}
	with := func(change func(c *caCert)) []byte {
		c := newCACert()
		change(&c)
		return c.der()
	}

	add("P-256 CA", true, with(func(*caCert) {}))
	add("P-384 CA", true, with(func(c *caCert) { c.key = p384Key() }))
	add("RSA CA", true, with(func(c *caCert) { c.key = rsaKey(derNull) }))
	add("Ed25519 CA", true, with(func(c *caCert) { c.key = ed25519Key(nil, 32) }))
	add("serial with a needed leading zero", true, with(func(c *caCert) { c.serial = tlv(tagInteger, []byte{0x00, 0x80}) }))
	add("path length and key usage", true, with(func(c *caCert) {
		c.extensions = [][]byte{extension(oidBasicConstraints, bcPathLength), extension(oidKeyUsage, keyUsageCertSign)}
	}))
	add("the extensions common tools write", true, with(func(c *caCert) {
		c.extensions = [][]byte{
			extension(oidBasicConstraints, bcCA), extension(oidKeyUsage, keyUsageCertSign),
			plainExtension(oidSubjectKeyID, subjectKeyID), plainExtension(oidAuthorityKeyID, authorityKeyID),
			plainExtension(oidAuthorityInfoAccess, authorityInfoAccess),
			extension(oidNameConstraints, nameConstraints), plainExtension(oidCertificatePolicies, anyPolicy),
		}
	}))

	addKeyCases(add, with)
	addEncodingCases(add, with)
	addExtensionCases(add, with)
	return f
}

type (
	addCase  func(name string, accept bool, der []byte)
	withCert func(change func(c *caCert)) []byte
)

func addKeyCases(add addCase, with withCert) {
	add("explicit curve parameters", false, with(func(c *caCert) { c.key = ecKey(explicitP256(), p256Point()) }))
	add("unsupported named curve", false, with(func(c *caCert) { c.key = ecKey(oidSecp256k1, secp256k1Point()) }))
	add("EC key without parameters", false, with(func(c *caCert) { c.key = ecKey(nil, p256Point()) }))
	add("compressed EC point", false, with(func(c *caCert) {
		p := p256Point()
		c.key = ecKey(oidP256, append([]byte{2 + p[64]&1}, p[1:33]...))
	}))
	add("RSA key without the NULL parameters", false, with(func(c *caCert) { c.key = rsaKey(nil) }))
	add("Ed25519 key with NULL parameters", false, with(func(c *caCert) { c.key = ed25519Key(derNull, 32) }))
	add("Ed25519 key of 31 bytes", false, with(func(c *caCert) { c.key = ed25519Key(nil, 31) }))
}

func addEncodingCases(add addCase, with withCert) {
	good := with(func(*caCert) {})
	add("byte after the certificate", false, append(bytes.Clone(good), 0x00))
	// good starts 30 81 nn: one length byte becomes two.
	add("certificate length with a leading zero byte", false, append([]byte{tagSequence, 0x82, 0x00}, good[2:]...))
	add("long-form length where the short form fits", false, with(func(c *caCert) {
		c.issuer = append([]byte{tagSequence, 0x81}, c.issuer[1:]...)
	}))
	add("indefinite length", false, with(func(c *caCert) {
		c.issuer = append(append([]byte{tagSequence, 0x80}, c.issuer[2:]...), 0x00, 0x00)
	}))
	add("two-byte tag in the issuer", false, with(func(c *caCert) { c.issuer = name([]byte{0x1f, 0x2a, 0x01, 'x'}) }))
	add("negative serial", false, with(func(c *caCert) { c.serial = tlv(tagInteger, []byte{0x80}) }))
	add("serial with a needless leading zero", false, with(func(c *caCert) { c.serial = tlv(tagInteger, []byte{0x00, 0x01}) }))
	add("empty serial", false, with(func(c *caCert) { c.serial = tlv(tagInteger) }))
	add("different signature algorithms inside and outside", false, with(func(c *caCert) {
		c.outerAlgorithm = seq(oidECDSAWithSHA384)
	}))
}

func addExtensionCases(add addCase, with withCert) {
	extensions := func(list ...[]byte) []byte {
		return with(func(c *caCert) { c.extensions = list })
	}
	bc := func(value []byte) []byte { return extension(oidBasicConstraints, value) }
	usage := extension(oidKeyUsage, keyUsageCertSign)

	add("not a CA", false, extensions(bc(bcNoCA)))
	add("no basicConstraints", false, extensions(usage))
	add("no extensions", false, extensions())
	add("basicConstraints twice, CA first", false, extensions(bc(bcCA), bc(bcNoCA)))
	add("basicConstraints twice, CA last", false, extensions(bc(bcNoCA), bc(bcCA)))
	add("another extension twice", false, extensions(bc(bcCA), usage, usage))
	add("version 1 with extensions", false, with(func(c *caCert) { c.version = nil }))
	add("version 2 with extensions", false, with(func(c *caCert) { c.version = version(1) }))
	add("CA flag that is not DER", false, extensions(bc(seq(tlv(tagBoolean, []byte{0x01})))))
	add("critical flag that is not DER", false, extensions(
		seq(oidBasicConstraints, tlv(tagBoolean, []byte{0x01}), tlv(tagOctetString, bcCA))))
	add("critical subject key identifier", false, extensions(bc(bcCA), extension(oidSubjectKeyID, subjectKeyID)))
	add("critical authority key identifier", false, extensions(bc(bcCA), extension(oidAuthorityKeyID, authorityKeyID)))
	add("critical authority information access", false, extensions(
		bc(bcCA), extension(oidAuthorityInfoAccess, authorityInfoAccess)))
	add("path length with a needless leading zero", false, extensions(
		bc(seq(derTrue, tlv(tagInteger, []byte{0x00, 0x00})))))
	add("negative path length", false, extensions(bc(seq(derTrue, tlv(tagInteger, []byte{0xff})))))
}
