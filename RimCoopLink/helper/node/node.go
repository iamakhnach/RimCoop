// Package node joins the helper to a tailnet with tsnet and forwards RimCoop's connection.
package node

import (
	"context"
	"crypto/sha256"
	"encoding/hex"
	"errors"
	"fmt"
	"net"
	"net/netip"
	"os"
	"path/filepath"
	"regexp"
	"time"

	"tailscale.com/client/local"
	"tailscale.com/envknob"
	"tailscale.com/tailcfg"
	"tailscale.com/tsnet"

	"github.com/iamakhnach/RimCoop/RimCoopLink/helper/bridge"
	"github.com/iamakhnach/RimCoop/RimCoopLink/helper/invite"
)

// RimCoop lets in at most 16 connections at once.
const maxConnections = 16

// Config is what both roles need.
type Config struct {
	Dir        string // where node keys are kept between runs
	ControlURL string // empty: Tailscale's own; tests point it at a local one
	Logf       func(format string, args ...any)
}

var secret = regexp.MustCompile(`tskey-[A-Za-z0-9_-]+`)

// Status is what the mod shows while the connection is open.
type Status struct {
	Guests int  // host: connections from guests open now
	Online bool // guest: the host answers
	Relay  bool // guest: through Tailscale's relay, not directly
	Ms     int  // guest: round trip
}

// Error carries a code the mod translates; the text is for logs.
type Error struct {
	Code string
	Err  error
}

func (e *Error) Error() string { return e.Err.Error() }
func (e *Error) Unwrap() error { return e.Err }

// How often the guest checks the host.
var pingEvery = 5 * time.Second

// Redact hides Tailscale keys in text that may reach a log.
func Redact(s string) string { return secret.ReplaceAllString(s, "tskey-…") }

func up(ctx context.Context, cfg Config, state, authKey string) (*tsnet.Server, netip.Addr, error) {
	// Players did not ask to send tsnet's logs to Tailscale.
	envknob.SetNoLogsNoSupport()
	dir := filepath.Join(cfg.Dir, state)
	if err := os.MkdirAll(dir, 0o700); err != nil {
		return nil, netip.Addr{}, &Error{"files", err}
	}
	s := &tsnet.Server{
		Dir:        dir,
		Hostname:   "rimcoop",
		AuthKey:    authKey,
		ControlURL: cfg.ControlURL,
		UserLogf: func(format string, args ...any) {
			if cfg.Logf != nil {
				cfg.Logf("%s", Redact(fmt.Sprintf(format, args...)))
			}
		},
	}
	ctx, cancel := context.WithTimeout(ctx, 90*time.Second)
	defer cancel()
	status, err := s.Up(ctx)
	if err != nil {
		s.Close()
		code := "login"
		if errors.Is(ctx.Err(), context.DeadlineExceeded) {
			code = "login_timeout"
		}
		return nil, netip.Addr{}, &Error{code, errors.New(Redact(err.Error()))}
	}
	for _, ip := range status.TailscaleIPs {
		if ip.Is4() {
			return s, ip, nil
		}
	}
	s.Close()
	return nil, netip.Addr{}, &Error{"login", errors.New("Tailscale gave no address")}
}

// Host forwards connections from the tailnet to RimCoop on this computer until ctx ends.
// ready receives the invite code for guests; it contains authKey. status may be nil.
func Host(ctx context.Context, cfg Config, authKey string, port uint16, room uint32, ready func(code string), status func(Status)) error {
	// Check the key before spending a minute on the network.
	probe := netip.AddrPortFrom(netip.MustParseAddr("100.64.0.1"), port)
	if _, err := invite.Encode(invite.Invite{AuthKey: authKey, Host: probe, Room: room}); err != nil {
		return err
	}
	// One state for all keys: the host keeps its address when the key is renewed.
	s, ip, err := up(ctx, cfg, "host", authKey)
	if err != nil {
		return err
	}
	defer s.Close()
	l, err := s.Listen("tcp", fmt.Sprintf(":%d", port))
	if err != nil {
		return &Error{"port", err}
	}
	code, err := invite.Encode(invite.Invite{AuthKey: authKey, Host: netip.AddrPortFrom(ip, port), Room: room})
	if err != nil {
		l.Close()
		return err
	}
	ready(code)
	local := fmt.Sprintf("127.0.0.1:%d", port)
	return bridge.Serve(ctx, l, func(ctx context.Context) (net.Conn, error) {
		var d net.Dialer
		return d.DialContext(ctx, "tcp", local)
	}, maxConnections, func(open int) {
		if status != nil {
			status(Status{Guests: open})
		}
	})
}

// Guest opens a port on 127.0.0.1 that leads to the host named in the code, until ctx ends.
// ready receives the address RimCoop has to connect to and the host's room code. status may be nil.
func Guest(ctx context.Context, cfg Config, code string, localPort uint16, ready func(local string, room uint32), status func(Status)) error {
	in, err := invite.Decode(code)
	if err != nil {
		return err
	}
	// A code from another host must not reuse an earlier network.
	sum := sha256.Sum256([]byte(in.AuthKey))
	s, _, err := up(ctx, cfg, "guest-"+hex.EncodeToString(sum[:6]), in.AuthKey)
	if err != nil {
		return err
	}
	defer s.Close()
	// Only this computer may use the port. Any free one if the usual is taken.
	l, err := net.Listen("tcp", fmt.Sprintf("127.0.0.1:%d", localPort))
	if err != nil {
		if l, err = net.Listen("tcp", "127.0.0.1:0"); err != nil {
			return &Error{"port", err}
		}
	}
	ready(l.Addr().String(), in.Room)
	if status != nil {
		lc, err := s.LocalClient()
		if err != nil {
			l.Close()
			return err
		}
		go watch(ctx, lc, in.Host.Addr(), status)
	}
	return bridge.Serve(ctx, l, func(ctx context.Context) (net.Conn, error) {
		ctx, cancel := context.WithTimeout(ctx, 20*time.Second)
		defer cancel()
		return s.Dial(ctx, "tcp", in.Host.String())
	}, maxConnections, nil)
}

// watch reports until ctx ends whether the host answers and by which way.
func watch(ctx context.Context, lc *local.Client, host netip.Addr, status func(Status)) {
	tick := time.NewTicker(pingEvery)
	defer tick.Stop()
	for {
		pingCtx, cancel := context.WithTimeout(ctx, 4*time.Second)
		r, err := lc.Ping(pingCtx, host, tailcfg.PingDisco)
		cancel()
		if ctx.Err() != nil {
			return
		}
		var now Status
		if err == nil && r.Err == "" {
			now = Status{Online: true, Relay: r.Endpoint == "" && r.PeerRelay == "", Ms: int(r.LatencySeconds * 1000)}
		}
		status(now)
		select {
		case <-ctx.Done():
			return
		case <-tick.C:
		}
	}
}
