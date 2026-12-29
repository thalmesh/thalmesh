import ThalmeshMessaging

extension RosterLoader {
    /// Rules C1-C3 per record, then C4 across the claims of a host.
    mutating func claimPass() {
        var byHost: [String: [Parsed<TMSchedulerClaim>]] = [:]
        for p in claimRecords {
            let c = p.msg
            guard let admin = roster.admins[p.signer], RosterRecord.verified(p.sr, by: admin.publicKey) else {
                reject(p, "C1", "not signed by a valid admin")
                continue
            }
            guard RosterFields.claimFieldsOK(c) else {
                reject(p, "C2", "bad fields")
                continue
            }
            guard roster.nodes[c.hostNodeID] != nil else {
                reject(p, "C3", "\(c.hostNodeID) is not a valid node")
                continue
            }
            byHost[c.hostNodeID, default: []].append(p)
        }
        for (host, claims) in byHost {
            roster.claims[host] = resolveClaims(host, claims)
        }
    }

    /// C4: the highest epoch wins. Claims at that epoch that name different
    /// roles are all rejected, and the host follows nobody: falling back to a
    /// lower epoch could bring back a scheduler that was replaced.
    private mutating func resolveClaims(_ host: String, _ claims: [Parsed<TMSchedulerClaim>]) -> HostClaim {
        let epoch = claims.map(\.msg.epoch).max() ?? 0
        for p in claims where p.msg.epoch != epoch {
            reject(p, "C4", "superseded by epoch \(epoch)")
        }
        let top = claims.filter { $0.msg.epoch == epoch }
        let roles = Set(top.map(\.msg.schedulerRole))
        if roles.count == 1, let role = roles.first {
            return HostClaim(hostNode: host, schedulerRole: role, epoch: epoch, conflict: false)
        }
        for p in top {
            reject(p, "C4", "claims at epoch \(epoch) name different roles for \(host)")
        }
        return HostClaim(hostNode: host, schedulerRole: "", epoch: epoch, conflict: true)
    }
}
