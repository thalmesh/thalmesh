using Thalmesh.Messaging.V1;

namespace Thalmesh.Identity.Roster;

internal sealed partial class LoaderState
{
    /// <summary>Rules C1-C3 per record, then C4 across the claims of a host.</summary>
    internal void ClaimPass()
    {
        var byHost = new Dictionary<string, List<ParsedRecord>>(StringComparer.Ordinal);
        foreach (var p in Of(RecordType.SchedulerClaim))
        {
            var c = (SchedulerClaim)p.Message;
            if (!Roster.AdminKeys.TryGetValue(p.Signer, out var admin) || !p.SignedBy(admin.PublicKey))
            {
                Reject(p, "C1", "not signed by a valid admin");
            }
            else if (!RecordFields.ClaimFieldsOk(c))
            {
                Reject(p, "C2", "bad fields");
            }
            else if (!Roster.TryGetNode(c.HostNodeId, out _))
            {
                Reject(p, "C3", $"\"{c.HostNodeId}\" is not a valid node");
            }
            else if (byHost.TryGetValue(c.HostNodeId, out var list))
            {
                list.Add(p);
            }
            else
            {
                byHost[c.HostNodeId] = [p];
            }
        }

        foreach (var (host, claims) in byHost)
        {
            Roster.HostClaims[host] = ResolveClaims(host, claims);
        }
    }

    // C4: the highest epoch wins. Claims at that epoch that name different roles are all rejected, and the host
    // follows nobody: falling back to a lower epoch could bring back a scheduler that was replaced.
    private HostClaim ResolveClaims(string host, List<ParsedRecord> claims)
    {
        var epoch = claims.Max(p => ((SchedulerClaim)p.Message).Epoch);
        foreach (var p in claims.Where(p => ((SchedulerClaim)p.Message).Epoch != epoch))
        {
            Reject(p, "C4", $"superseded by epoch {epoch}");
        }

        var top = claims.Where(p => ((SchedulerClaim)p.Message).Epoch == epoch).ToList();
        var roles = top.Select(p => ((SchedulerClaim)p.Message).SchedulerRole).Distinct(StringComparer.Ordinal).ToList();
        if (roles.Count == 1)
        {
            return new HostClaim(host, roles[0], epoch, Conflict: false);
        }

        foreach (var p in top)
        {
            Reject(p, "C4", $"claims at epoch {epoch} name different roles for {host}");
        }

        return new HostClaim(host, string.Empty, epoch, Conflict: true);
    }
}
