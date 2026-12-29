using Thalmesh.Messaging.V1;

namespace Thalmesh.Agent.Crypto;

/// <summary>Shorthand for a record's storage key in the copy, for records that already passed <see cref="RecordCheck"/>.</summary>
internal static class StoredKey
{
    /// <summary>The storage key of a record that has one.</summary>
    public static string Key(this SignedRecord record) => RosterRecordKey.Of(record)!;
}
