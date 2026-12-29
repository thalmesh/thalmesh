using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>Rules S1-S4: keeps the highest valid version.</summary>
    internal void ScopePass()
    {
        var valid = new List<ParsedRecord>();
        foreach (var p in Of(RecordType.Scope))
        {
            var s = (ScopeRecord)p.Message;
            if (!p.SignedBy(root.PublicKey))
            {
                Reject(p, "S1", "not signed by the scope root");
            }
            else if (!s.RootPublicKey.Span.SequenceEqual(root.PublicKey.ToBytes()))
            {
                Reject(p, "S2", "root_public_key is not the pinned root");
            }
            else if (!s.Hubs.All(TokenRules.IsValidNodeId))
            {
                Reject(p, "S3", "hubs holds a bad node id");
            }
            else
            {
                valid.Add(p);
            }
        }

        ChooseScope(valid);
    }

    private void ChooseScope(List<ParsedRecord> valid)
    {
        while (valid.Count > 0)
        {
            var (best, rest) = HighestScope(valid);
            if (best.Count == 1)
            {
                Roster.ScopeRecord = (ScopeRecord)best[0].Message;
                foreach (var p in rest)
                {
                    Reject(p, "S4", $"superseded by version {Roster.ScopeRecord.Version}");
                }

                return;
            }

            foreach (var p in best)
            {
                Reject(p, "S4", $"two different scope records with version {((ScopeRecord)p.Message).Version}");
            }

            valid = rest;
        }
    }

    /// <summary>Splits into the distinct records of the highest version and the rest. Byte-identical copies count once.</summary>
    private static (List<ParsedRecord> Best, List<ParsedRecord> Others) HighestScope(List<ParsedRecord> valid)
    {
        var top = valid.Max(p => ((ScopeRecord)p.Message).Version);
        var best = new List<ParsedRecord>();
        var rest = new List<ParsedRecord>();
        foreach (var p in valid)
        {
            if (((ScopeRecord)p.Message).Version != top)
            {
                rest.Add(p);
            }
            else if (!best.Any(b => b.Signed.Record.Span.SequenceEqual(p.Signed.Record.Span)))
            {
                best.Add(p);
            }
        }

        return (best, rest);
    }
}
