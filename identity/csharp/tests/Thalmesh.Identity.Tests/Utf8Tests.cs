using Google.Protobuf;
using Google.Protobuf.Reflection;
using Thalmesh.Identity.Wire;
using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Tests;

public class Utf8Tests
{
    private static readonly byte[] Bad = [0xff];

    [Fact]
    public void TablesNameExactlyTheStringFieldsOfTheProtoFiles()
    {
        Check(ScopeRecord.Descriptor, WireSchemas.Scope);
        Check(AdminRecord.Descriptor, WireSchemas.Admin);
        Check(NodeRecord.Descriptor, WireSchemas.Node);
        Check(EpochKeyRecord.Descriptor, WireSchemas.EpochKey);
        Check(RevocationRecord.Descriptor, WireSchemas.Revocation);
        Check(LeaseRecord.Descriptor, WireSchemas.Lease);
        Check(SchedulerClaim.Descriptor, WireSchemas.Claim);
        Check(JoinRequest.Descriptor, WireSchemas.JoinRequest);
        Check(JoinBundle.Descriptor, WireSchemas.JoinBundle);
        Check(Body.Descriptor, WireSchemas.Body);
    }

    [Fact]
    public void InvalidUtf8IsRefusedInAFieldAndInANestedMessage()
    {
        Assert.False(StrictUtf8.TryParse(Body.Parser, Field(14, Bad), WireSchemas.Body, out _));
        Assert.False(StrictUtf8.TryParse(Body.Parser, Field(8, Field(2, Bad)), WireSchemas.Body, out _));
        Assert.False(StrictUtf8.TryParse(Body.Parser, Field(3, Field(1, Bad)), WireSchemas.Body, out _));
        Assert.False(StrictUtf8.TryParse(NodeRecord.Parser, Field(8, Bad), WireSchemas.Node, out _));
        Assert.False(StrictUtf8.TryParse(JoinRequest.Parser, Field(2, [0xc0, 0xaf]), WireSchemas.JoinRequest, out _));
    }

    [Fact]
    public void ValidUtf8AndBytesFieldsPass()
    {
        var kind = Field(14, "k\u00e9"u8.ToArray());
        Assert.True(StrictUtf8.TryParse(Body.Parser, kind, WireSchemas.Body, out var body));
        Assert.Equal("k\u00e9", body.Kind);
        Assert.True(StrictUtf8.TryParse(Body.Parser, Field(15, Bad), WireSchemas.Body, out _));
    }

    [Fact]
    public void AGroupBeforeTheFieldDoesNotHideIt()
    {
        // field 100 as a group (start 0xa3 0x06, end 0xa4 0x06) holding a varint, then the bad string.
        byte[] group = [0xa3, 0x06, 0x08, 0x01, 0xa4, 0x06];
        Assert.False(StrictUtf8.IsValid([.. group, .. Field(14, Bad)], WireSchemas.Body));
    }

    private static byte[] Field(int number, byte[] value) => [(byte)((number << 3) | 2), (byte)value.Length, .. value];

    private static void Check(MessageDescriptor descriptor, WireSchema schema)
    {
        var strings = descriptor.Fields.InFieldNumberOrder().Where(f => f.FieldType == FieldType.String).Select(f => f.FieldNumber);
        Assert.Equal(strings, schema.Strings.Order());
        foreach (var (field, sub) in schema.Nested)
        {
            Check(descriptor.Fields[field].MessageType, sub);
        }

        var messages = descriptor.Fields.InFieldNumberOrder().Where(f => f.FieldType == FieldType.Message).Select(f => f.FieldNumber).Where(n => schema.Nested.Any(x => x.Field == n));
        Assert.Equal(schema.Nested.Select(n => n.Field).Order(), messages.Order());
    }
}
