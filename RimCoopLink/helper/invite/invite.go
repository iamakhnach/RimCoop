// Package invite packs what a guest needs into one line the host sends to a friend.
// The line holds a Tailscale auth key: it is a secret and must never be logged.
package invite

import (
	"encoding/base64"
	"encoding/binary"
	"errors"
	"hash/crc32"
	"net/netip"
	"strings"
)

const prefix = "RCL2-"

// Invite is the content of a code.
type Invite struct {
	AuthKey string
	Host    netip.AddrPort // the host's address inside the tailnet
	Room    uint32         // RimCoop's six-digit room code
}

var (
	ErrNotInvite = errors.New("это не код приглашения RimCoop Link")
	ErrDamaged   = errors.New("код приглашения повреждён: скопируйте его целиком")
	ErrKey       = errors.New("нужен ключ Tailscale, начинающийся с tskey-auth-")
	ErrHost      = errors.New("в коде нет адреса хоста в сети Tailscale")
	ErrRoom      = errors.New("код комнаты RimCoop состоит из шести цифр")
)

// The address range Tailscale gives to devices: a code cannot send the game elsewhere.
var tailnet = netip.MustParsePrefix("100.64.0.0/10")

func (i Invite) check() error {
	if !strings.HasPrefix(i.AuthKey, "tskey-auth-") {
		return ErrKey
	}
	if !i.Host.Addr().Is4() || !tailnet.Contains(i.Host.Addr()) || i.Host.Port() == 0 {
		return ErrHost
	}
	if i.Room > 999999 {
		return ErrRoom
	}
	return nil
}

// Encode returns the code for i.
func Encode(i Invite) (string, error) {
	if err := i.check(); err != nil {
		return "", err
	}
	ip := i.Host.Addr().As4()
	b := append([]byte{}, ip[:]...)
	b = binary.BigEndian.AppendUint16(b, i.Host.Port())
	b = binary.BigEndian.AppendUint32(b, i.Room)
	b = append(b, i.AuthKey...)
	b = binary.BigEndian.AppendUint32(b, crc32.ChecksumIEEE(b))
	return prefix + base64.RawURLEncoding.EncodeToString(b), nil
}

// Decode reads a code as pasted from a chat: spaces and line breaks are ignored.
func Decode(code string) (Invite, error) {
	code = strings.Join(strings.Fields(code), "")
	body, ok := strings.CutPrefix(code, prefix)
	if !ok {
		return Invite{}, ErrNotInvite
	}
	b, err := base64.RawURLEncoding.DecodeString(body)
	if err != nil || len(b) < 14 {
		return Invite{}, ErrDamaged
	}
	data, sum := b[:len(b)-4], binary.BigEndian.Uint32(b[len(b)-4:])
	if crc32.ChecksumIEEE(data) != sum {
		return Invite{}, ErrDamaged
	}
	i := Invite{
		AuthKey: string(data[10:]),
		Host:    netip.AddrPortFrom(netip.AddrFrom4([4]byte(data[:4])), binary.BigEndian.Uint16(data[4:6])),
		Room:    binary.BigEndian.Uint32(data[6:10]),
	}
	if err := i.check(); err != nil {
		return Invite{}, err
	}
	return i, nil
}
