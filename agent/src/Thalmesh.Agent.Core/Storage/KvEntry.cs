namespace Thalmesh.Agent.Storage;

/// <summary>One key of a key-value bucket with its value and revision.</summary>
public sealed record KvEntry(string Key, byte[] Value, ulong Revision);
