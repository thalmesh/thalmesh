package sealcore

import (
	"errors"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/encoding/protowire"
	"google.golang.org/protobuf/proto"
)

// Buckets maps each size bucket to its exact plaintext length.
var Buckets = []struct {
	Bucket thalmeshv1.SizeBucket
	Size   int
}{
	{thalmeshv1.SizeBucket_SIZE_BUCKET_1K, 1024},
	{thalmeshv1.SizeBucket_SIZE_BUCKET_4K, 4096},
	{thalmeshv1.SizeBucket_SIZE_BUCKET_16K, 16384},
	{thalmeshv1.SizeBucket_SIZE_BUCKET_64K, 65536},
}

// BucketSize returns the exact plaintext length of b, or 0 if unknown.
func BucketSize(b thalmeshv1.SizeBucket) int {
	for _, x := range Buckets {
		if x.Bucket == b {
			return x.Size
		}
	}
	return 0
}

// ErrTooLarge reports a SignedBody that does not fit the 64K bucket.
var ErrTooLarge = errors.New("seal: body too large for the 64K bucket")

// Pad serializes sb with zero padding so the result is exactly the size of
// the smallest bucket it fits exactly (contracts 1.6). sb is serialized as
// body (field 1) and signature (field 2) in field order; for a gap g > 0
// padding (field 3) is appended: tag 0x1a, varint(n), n zero bytes, with
// n >= 1 (an empty field would not be serialized by every encoder), costing
// 1 + len(varint(n)) + n. Some gaps cannot be hit (1, 2, 130 and wherever
// the varint grows); then the next bucket is used.
func Pad(sb *thalmeshv1.SignedBody) ([]byte, thalmeshv1.SizeBucket, error) {
	core, err := proto.MarshalOptions{Deterministic: true}.Marshal(&thalmeshv1.SignedBody{
		Body: sb.GetBody(), Signature: sb.GetSignature(),
	})
	if err != nil {
		return nil, 0, err
	}
	for _, b := range Buckets {
		if out, ok := padTo(core, b.Size); ok {
			return out, b.Bucket, nil
		}
	}
	return nil, 0, ErrTooLarge
}

func padTo(core []byte, size int) ([]byte, bool) {
	if len(core) == size {
		return core, true
	}
	for vlen := 1; vlen <= 3; vlen++ {
		p := size - len(core) - 1 - vlen
		if p < 1 || protowire.SizeVarint(uint64(p)) != vlen {
			continue
		}
		out := append([]byte(nil), core...)
		out = protowire.AppendTag(out, 3, protowire.BytesType)
		out = protowire.AppendVarint(out, uint64(p))
		return append(out, make([]byte, p)...), true
	}
	return nil, false
}
