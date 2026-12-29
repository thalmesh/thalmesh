package sealcore

import (
	"testing"

	"github.com/thalmesh/thalmesh-messaging/go/thalmeshv1"
	"google.golang.org/protobuf/proto"
)

func TestPadExactForEverySize(t *testing.T) {
	for n := 0; n < 5000; n++ {
		out, b, err := Pad(&thalmeshv1.SignedBody{Body: make([]byte, n)})
		if err != nil || len(out) != BucketSize(b) {
			t.Fatalf("body %d: %v, %d bytes for bucket %v", n, err, len(out), b)
		}
		var sb thalmeshv1.SignedBody
		if proto.Unmarshal(out, &sb) != nil || len(sb.GetBody()) != n {
			t.Fatalf("body %d does not round-trip", n)
		}
	}
	if _, _, err := Pad(&thalmeshv1.SignedBody{Body: make([]byte, 70000)}); err != ErrTooLarge {
		t.Fatal("oversize accepted")
	}
}

func TestPadUnreachableGaps(t *testing.T) {
	// The unpadded form is 1 + len(varint(n)) + n = n + 3 bytes for a body
	// of 128 <= n < 16384 bytes; aim it at 1024 - gap.
	for _, gap := range []int{1, 2, 130} {
		n := 1024 - gap - 3
		out, b, err := Pad(&thalmeshv1.SignedBody{Body: make([]byte, n)})
		if err != nil || b != thalmeshv1.SizeBucket_SIZE_BUCKET_4K || len(out) != 4096 {
			t.Fatalf("gap %d: bucket %v, %d bytes, %v", gap, b, len(out), err)
		}
	}
	for _, gap := range []int{0, 3, 129, 131} {
		n := 1024 - gap - 3
		if _, b, _ := Pad(&thalmeshv1.SignedBody{Body: make([]byte, n)}); b != thalmeshv1.SizeBucket_SIZE_BUCKET_1K {
			t.Fatalf("gap %d: bucket %v", gap, b)
		}
	}
}
