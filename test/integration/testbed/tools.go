package testbed

import (
	"fmt"
	"net"
	"os"
	"time"
)

// Tools are the built pieces, found through environment variables that scripts/integration.sh sets.
type Tools struct {
	NatsServer string // IT_NATS_SERVER: nats-server binary
	Dotnet     string // IT_DOTNET: the official .NET SDK's dotnet
	HubCLI     string // IT_HUB_CLI: thalmesh-hub (hub/src/Thalmesh.Hub) dll
	Agent      string // IT_AGENT: thalmesh-agent (agent/src/Thalmesh.Agent) dll
	IDCLI      string // IT_ID_CLI: thalmesh-id binary (identity/cmd/thalmesh-id)
	BusDriver  string // IT_BUS_DRIVER: the host client bus driver binary
	AppDriver  string // IT_APP_DRIVER: the app client driver binary ("" when it was not built)
	PidFile    string // IT_PIDFILE: every started pid is appended here
}

// ToolsFromEnv reads the tool paths; a missing required tool is an error, so the tests fail and never skip.
func ToolsFromEnv() (Tools, error) {
	t := Tools{
		NatsServer: os.Getenv("IT_NATS_SERVER"),
		Dotnet:     os.Getenv("IT_DOTNET"),
		HubCLI:     os.Getenv("IT_HUB_CLI"),
		Agent:      os.Getenv("IT_AGENT"),
		IDCLI:      os.Getenv("IT_ID_CLI"),
		BusDriver:  os.Getenv("IT_BUS_DRIVER"),
		AppDriver:  os.Getenv("IT_APP_DRIVER"),
		PidFile:    os.Getenv("IT_PIDFILE"),
	}
	required := map[string]string{
		"IT_NATS_SERVER": t.NatsServer, "IT_DOTNET": t.Dotnet, "IT_HUB_CLI": t.HubCLI,
		"IT_AGENT": t.Agent, "IT_ID_CLI": t.IDCLI, "IT_BUS_DRIVER": t.BusDriver,
	}
	for name, path := range required {
		if path == "" {
			return t, fmt.Errorf("%s is not set: run scripts/integration.sh", name)
		}
		if _, err := os.Stat(path); err != nil {
			return t, fmt.Errorf("%s: %w", name, err)
		}
	}
	return t, nil
}

// childTimeout bounds every short-lived child (the host client driver, thalmesh-id), so a hung one fails the test with
// its name instead of waiting for the go test timeout.
const childTimeout = 30 * time.Second

// Consistently polls holds every 200 ms for the whole of within and reports whether it held every time; it returns at
// the first failure. It is the check that something does not happen.
func Consistently(within time.Duration, holds func() bool) bool {
	deadline := time.Now().Add(within)
	for time.Now().Before(deadline) {
		if !holds() {
			return false
		}
		time.Sleep(200 * time.Millisecond)
	}
	return holds()
}

// waitListening waits until something accepts on 127.0.0.1:port.
func waitListening(port int, within time.Duration) error {
	deadline := time.Now().Add(within)
	for time.Now().Before(deadline) {
		c, err := net.DialTimeout("tcp", fmt.Sprintf("127.0.0.1:%d", port), 200*time.Millisecond)
		if err == nil {
			c.Close()
			return nil
		}
		time.Sleep(100 * time.Millisecond)
	}
	return fmt.Errorf("nothing listens on 127.0.0.1:%d after %s", port, within)
}

// Eventually polls cond every 200 ms until it holds or within passes.
func Eventually(within time.Duration, cond func() bool) bool {
	deadline := time.Now().Add(within)
	for {
		if cond() {
			return true
		}
		if time.Now().After(deadline) {
			return false
		}
		time.Sleep(200 * time.Millisecond)
	}
}
