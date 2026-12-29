package testbed

import (
	"fmt"
	"os"
	"os/exec"
	"strconv"
	"sync"
	"syscall"
	"time"
)

// Proc is one process the testbed started. Its output goes to a log file in the run folder.
type Proc struct {
	Name string
	Log  string
	cmd  *exec.Cmd
	done chan struct{}
	err  error
}

// procs tracks every process so Close can stop all of them, and records pids in a file so the run script can kill
// leftovers when the test binary itself was killed.
type procs struct {
	mu      sync.Mutex
	list    []*Proc
	pidFile string
	home    string // HOME of every started process: a folder in the run, never the real one
}

func (ps *procs) start(name, logPath string, env []string, bin string, args ...string) (*Proc, error) {
	out, err := os.OpenFile(logPath, os.O_CREATE|os.O_WRONLY|os.O_APPEND, 0o600)
	if err != nil {
		return nil, err
	}
	cmd := exec.Command(bin, args...)
	cmd.Stdout, cmd.Stderr = out, out
	cmd.Env = append(os.Environ(), env...)
	if ps.home != "" {
		cmd.Env = append(cmd.Env, "HOME="+ps.home)
	}
	cmd.SysProcAttr = &syscall.SysProcAttr{Setpgid: true}
	if err := cmd.Start(); err != nil {
		out.Close()
		return nil, fmt.Errorf("start %s: %w", name, err)
	}
	p := &Proc{Name: name, Log: logPath, cmd: cmd, done: make(chan struct{})}
	ps.mu.Lock()
	ps.list = append(ps.list, p)
	ps.writePidsLocked()
	ps.mu.Unlock()
	go func() {
		p.err = cmd.Wait()
		out.Close()
		close(p.done)
		// Reaped: its pid may be reused by anything on this Mac, so the run script must not kill it any more.
		ps.mu.Lock()
		ps.writePidsLocked()
		ps.mu.Unlock()
	}()
	return p, nil
}

// writePidsLocked rewrites the pid file with the processes still running (each the leader of its own process group,
// Setpgid), so the run script kills only those, by group, when the test binary itself was killed. ps.mu is held.
func (ps *procs) writePidsLocked() {
	if ps.pidFile == "" {
		return
	}
	var b []byte
	for _, p := range ps.list {
		if p.Running() {
			b = strconv.AppendInt(b, int64(p.Pid()), 10)
			b = append(b, '\n')
		}
	}
	tmp := ps.pidFile + ".tmp"
	if os.WriteFile(tmp, b, 0o600) == nil {
		_ = os.Rename(tmp, ps.pidFile)
	}
}

// stopAll stops every process still running, newest first.
func (ps *procs) stopAll() {
	ps.mu.Lock()
	list := append([]*Proc(nil), ps.list...)
	ps.mu.Unlock()
	for i := len(list) - 1; i >= 0; i-- {
		list[i].Stop()
	}
}

// Pid is the process id.
func (p *Proc) Pid() int { return p.cmd.Process.Pid }

// Running reports whether the process has not exited.
func (p *Proc) Running() bool {
	select {
	case <-p.done:
		return false
	default:
		return true
	}
}

// Signal sends sig to the process.
func (p *Proc) Signal(sig syscall.Signal) error { return p.cmd.Process.Signal(sig) }

// Kill ends the process at once, like a crash, and waits for it.
func (p *Proc) Kill() {
	if p.Running() {
		_ = p.cmd.Process.Kill()
	}
	<-p.done
}

// Stop asks the process to end and kills it after 5 s.
func (p *Proc) Stop() {
	if !p.Running() {
		return
	}
	_ = p.cmd.Process.Signal(syscall.SIGTERM)
	select {
	case <-p.done:
	case <-time.After(5 * time.Second):
		p.Kill()
	}
}

// Tail returns the last n bytes of the process's log, for failure messages.
func (p *Proc) Tail(n int) string {
	data, err := os.ReadFile(p.Log)
	if err != nil {
		return ""
	}
	if len(data) > n {
		data = data[len(data)-n:]
	}
	return string(data)
}
