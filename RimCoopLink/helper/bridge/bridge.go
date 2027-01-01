// Package bridge pipes TCP connections between two networks. It knows nothing about
// Tailscale, so it is tested over loopback.
package bridge

import (
	"context"
	"io"
	"net"
	"sync"
)

// Dial opens the far side of one forwarded connection.
type Dial func(ctx context.Context) (net.Conn, error)

// Serve accepts connections on l and pipes each one to a new connection from dial,
// until ctx ends or l fails. It closes l and every open connection before returning.
// limit caps the connections open at once. changed, if not nil, gets the number open after each change.
func Serve(ctx context.Context, l net.Listener, dial Dial, limit int, changed func(open int)) error {
	ctx, cancel := context.WithCancel(ctx)
	var wg sync.WaitGroup
	defer wg.Wait()
	defer cancel()
	context.AfterFunc(ctx, func() { l.Close() })

	slots := make(chan struct{}, limit)
	var mu sync.Mutex
	open := 0
	count := func(d int) {
		mu.Lock()
		defer mu.Unlock()
		open += d
		if changed != nil && ctx.Err() == nil {
			changed(open)
		}
	}
	for {
		in, err := l.Accept()
		if err != nil {
			if ctx.Err() != nil {
				return nil
			}
			return err
		}
		select {
		case slots <- struct{}{}:
		default:
			in.Close()
			continue
		}
		wg.Add(1)
		go func() {
			defer wg.Done()
			defer func() { <-slots }()
			count(1)
			defer count(-1)
			pipe(ctx, in, dial)
		}()
	}
}

// pipe copies both ways; when either side ends, both are closed: RimCoop never half-closes.
func pipe(ctx context.Context, in net.Conn, dial Dial) {
	defer in.Close()
	out, err := dial(ctx)
	if err != nil {
		return
	}
	defer out.Close()

	stop := context.AfterFunc(ctx, func() { in.Close(); out.Close() })
	defer stop()

	done := make(chan struct{}, 2)
	go func() { io.Copy(out, in); done <- struct{}{} }()
	go func() { io.Copy(in, out); done <- struct{}{} }()
	<-done
	in.Close()
	out.Close()
	<-done
}
