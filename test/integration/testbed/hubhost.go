package testbed

// prepareHubHost gives the hub a node server and agent (Options.HubAgents) and lets the agent render its configuration,
// which creates the hub client's seed that the hub service's local_agent names. It runs before the hub service starts.
func (b *Bed) prepareHubHost(h *Hub) error {
	if !b.opts.HubAgents {
		return nil
	}
	ports, err := b.ports.pick(2)
	if err != nil {
		return portsError("hub host "+h.ID, err)
	}
	h.Host = &Node{ID: h.ID, Dir: h.Member.State, Member: h.Member, Port: ports[0], Monitor: ports[1], hubHost: true}
	return b.writeNodeFiles(h.Host)
}

// startHubHosts starts each hub host's node server and agent, once the hubs have every record.
func (b *Bed) startHubHosts() error {
	for _, id := range b.Scope.Hubs {
		if h := b.Hubs[id]; h.Host != nil {
			b.ports.release(h.Host.ports()...)
		}
	}
	for _, id := range b.Scope.Hubs {
		h := b.Hubs[id]
		if h.Host == nil {
			continue
		}
		if err := b.StartNodeServer(h.Host); err != nil {
			return err
		}
		if err := b.StartAgent(h.Host); err != nil {
			return err
		}
	}
	return nil
}

// CrashHostOf kills everything on a hub's host at once: its hub server and service, and its node server and agent.
func (b *Bed) CrashHostOf(h *Hub) {
	if h.Host != nil {
		h.Host.Agent.Kill()
		h.Host.Server.Kill()
	}
	b.CrashHub(h)
}
