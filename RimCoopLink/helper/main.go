// rimcoop-link runs next to RimWorld and carries RimCoop's connection over Tailscale.
//
// The mod starts it, reads one JSON object per line from stdout and closes stdin to stop it.
// Secrets come from the environment, never from arguments, which other programs can see.
package main

import (
	"context"
	"encoding/json"
	"errors"
	"flag"
	"fmt"
	"io"
	"os"
	"os/signal"
	"strconv"
	"sync"
	"syscall"

	"github.com/iamakhnach/RimCoop/RimCoopLink/helper/invite"
	"github.com/iamakhnach/RimCoop/RimCoopLink/helper/node"
)

type event struct {
	Event   string `json:"event"` // "ready", "status" or "error"
	Code    string `json:"code,omitempty"`
	Address string `json:"address,omitempty"`
	Room    string `json:"room,omitempty"`
	Error   string `json:"error,omitempty"` // a code the mod translates
	Message string `json:"message,omitempty"`
	Guests  int    `json:"guests,omitempty"`
	Online  bool   `json:"online,omitempty"`
	Relay   bool   `json:"relay,omitempty"`
	Ms      int    `json:"ms,omitempty"`
}

// Empty means Tailscale's own servers; only the test of this program sets another.
var controlURL string

var out sync.Mutex

func emit(e event) {
	out.Lock()
	defer out.Unlock()
	json.NewEncoder(os.Stdout).Encode(e)
}

func status(s node.Status) {
	emit(event{Event: "status", Guests: s.Guests, Online: s.Online, Relay: s.Relay, Ms: s.Ms})
}

var inviteCodes = map[error]string{
	invite.ErrNotInvite: "not_invite",
	invite.ErrDamaged:   "damaged",
	invite.ErrKey:       "bad_key",
	invite.ErrHost:      "bad_host",
	invite.ErrRoom:      "bad_room",
}

func errorCode(err error) string {
	var coded *node.Error
	if errors.As(err, &coded) {
		return coded.Code
	}
	for known, code := range inviteCodes {
		if errors.Is(err, known) {
			return code
		}
	}
	return "internal"
}

func main() {
	if err := run(); err != nil {
		emit(event{Event: "error", Error: errorCode(err), Message: node.Redact(err.Error())})
		os.Exit(1)
	}
}

func run() error {
	if len(os.Args) < 2 || os.Args[1] != "host" && os.Args[1] != "join" {
		return fmt.Errorf("использование: rimcoop-link host|join --state <папка> [--port N]")
	}
	role := os.Args[1]
	flags := flag.NewFlagSet(role, flag.ContinueOnError)
	flags.SetOutput(os.Stderr)
	state := flags.String("state", "", "папка для ключей этого компьютера")
	port := flags.Uint("port", 0, "host: порт RimCoop (30503); join: порт на этом компьютере (30504)")
	room := flags.Uint("room", 0, "host: код комнаты RimCoop")
	if err := flags.Parse(os.Args[2:]); err != nil {
		return err
	}
	if *state == "" || *port > 65535 || *room > 999999 {
		return fmt.Errorf("нужны --state и порт до 65535")
	}

	ctx, stop := signal.NotifyContext(context.Background(), os.Interrupt, syscall.SIGTERM)
	defer stop()
	ctx, cancel := context.WithCancel(ctx)
	defer cancel()
	// The game holds stdin open: when it closes or crashes, the helper goes too.
	go func() { io.Copy(io.Discard, os.Stdin); cancel() }()

	cfg := node.Config{Dir: *state, ControlURL: controlURL, Logf: func(f string, a ...any) { fmt.Fprintf(os.Stderr, f+"\n", a...) }}
	if role == "host" {
		if *port == 0 {
			*port = 30503
		}
		return node.Host(ctx, cfg, os.Getenv("TS_AUTHKEY"), uint16(*port), uint32(*room), func(code string) {
			emit(event{Event: "ready", Code: code})
		}, status)
	}
	if *port == 0 {
		*port = 30504
	}
	return node.Guest(ctx, cfg, os.Getenv("RIMCOOP_INVITE"), uint16(*port), func(local string, room uint32) {
		number := strconv.FormatUint(uint64(room), 10)
		for len(number) < 6 {
			number = "0" + number
		}
		emit(event{Event: "ready", Address: local, Room: number})
	}, status)
}
