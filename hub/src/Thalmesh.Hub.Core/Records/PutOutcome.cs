namespace Thalmesh.Hub.Records;

/// <summary>What a roster put did. Storage is monotone: a record is stored or already there, or refused on its own.</summary>
public enum PutOutcome
{
    /// <summary>Stored, under its contract key or as a conflict.</summary>
    Stored,

    /// <summary>The same record (type, record bytes, signer) was already stored; nothing changed.</summary>
    Identical,

    /// <summary>Refused by a check on the record alone (see the verdict's reason).</summary>
    Refused,

    /// <summary>
    /// Not stored: the same signer already has a newer version of the same record under its key (epoch records by
    /// created_at, then the greater epoch key id), the only true supersession.
    /// </summary>
    Superseded,
}
