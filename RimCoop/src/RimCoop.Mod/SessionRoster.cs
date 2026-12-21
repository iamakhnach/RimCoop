using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Who is in the session. A guest sends its player name right after connecting; the host keeps the
/// names and sends everyone the list of players with what each is doing (in the lobby, loading the
/// colony, playing) every two seconds and whenever it changes.
/// </summary>
public static partial class Session {
 static readonly Dictionary<Peer, string> peerNames = new Dictionary<Peer, string>();
 static List<RosterEntry> roster = new List<RosterEntry>();
 static double nextRoster;
 static string lastRosterKey = "";
 /// <summary>Guest: what the host allows guests (DevTools.Off, HostOnly, Everyone), from the last player list.</summary>
 internal static int HostGuestCheats;

 /// <summary>Players in the session, the host first. Empty when not in a session.</summary>
 public static IReadOnlyList<RosterEntry> Players {
  get {
   if (Hosting) return HostRoster(-1);
   if (client == null || !client.Connected) return Array.Empty<RosterEntry>();
   if (roster.Count > 0) roster[0].Link = client.MeasureLink();
   return roster;
  }
 }

 /// <summary>This player's name: the mod setting, else the Steam name, else "Player".</summary>
 public static string PlayerName {
  get {
   string name = RosterWire.CleanName(RimCoopSettings.Current.playerName);
   if (name.Length == 0) { try { name = RosterWire.CleanName(SteamUtility.SteamPersonaName); } catch { } }
   if (name.Length == 0 || name == "???") name = "RimCoop.DefaultPlayerName".Translate();
   return name;
  }
 }

 internal static string NameOf(Peer peer) => peerNames.TryGetValue(peer, out var n) && n.Length > 0 ? n : "RimCoop.GuestN".Translate(guests.IndexOf(peer) + 1);

 static List<RosterEntry> HostRoster(int you) {
  var list = new List<RosterEntry> { new RosterEntry { Name = PlayerName, Host = true, State = lobbyActive ? RosterState.InLobby : RosterState.Playing, You = you < 0 } };
  foreach (var p in guests.Where(g => g.Connected)) {
   var state = lobbyActive ? RosterState.InLobby
    : checkpointWaiting.Contains(p) || checkpointSenders.ContainsKey(p) || lockWaiting.Contains(p) ? RosterState.Loading : RosterState.Playing;
   list.Add(new RosterEntry { Name = NameOf(p), State = state, Link = GuestLink(p) });
  }
  if (list.Count > RosterWire.MaxPlayers) list.RemoveRange(RosterWire.MaxPlayers, list.Count - RosterWire.MaxPlayers);
  return list;
 }

 static LinkStats GuestLink(Peer peer) {
  if (lockHost == null || lockWaiting.Contains(peer) || !peerAckTick.TryGetValue(peer, out int ack))
   return peer.MeasureLink(stepAckMs: -1);
  return peer.MeasureLink(PeerDelayMs(peer), lockHost.Tick - ack);
 }

 // The guest can measure ticks it has received locally. The roster carries the host's confirmed gap,
 // which also includes steps still in flight and acknowledgements the host has not seen yet.
 internal static int? LocalQueuedTicks => lockClient != null && !lockClientPending ? guestQueuedTicks : (int?)null;

 /// <summary>Host: a guest's Profile frame.</summary>
 internal static bool HostHandleProfile(Peer peer, Frame frame) {
  if (frame.Kind != Kind.Profile) return false;
  string name = RosterWire.Profile(frame.Payload);
  peerNames[peer] = RosterWire.UniqueName(name, guests.Where(g => g != peer).Select(NameOf).Concat(new[] { PlayerName }));
  CoopLog.Write("SESSION", "Player \"" + NameOf(peer) + "\" connected");
  nextRoster = 0;
  return true;
 }

 /// <summary>Host: sends the list of players when it changes, and every two seconds.</summary>
 static void HostSendRoster() {
  foreach (var stale in peerNames.Keys.Where(p => !guests.Contains(p)).ToList()) peerNames.Remove(stale);
  double now = Time.realtimeSinceStartup;
  var list = HostRoster(-1);
  byte cheats = (byte)DevTools.GuestAccess;
  string key = cheats + "#" + string.Join("|", list.Select(e => e.Name + ":" + e.State + ":" + e.PingMs / 50));
  if (key == lastRosterKey && now < nextRoster) return;
  lastRosterKey = key; nextRoster = now + 2;
  var connected = guests.Where(g => g.Connected).ToList();
  for (int i = 0; i < connected.Count; i++) {
   try { connected[i].Send(Kind.Roster, RosterWire.Encode(list, i + 1, cheats)); } catch (Exception e) { Log.Warning("[RimCoop] Player list send failed: " + e.Message); }
  }
 }

 /// <summary>Guest: the Roster frame.</summary>
 internal static bool ClientHandleRoster(Frame frame) {
  if (frame.Kind != Kind.Roster) return false;
  roster = RosterWire.Decode(frame.Payload, out var cheats);
  HostGuestCheats = cheats;
  // The list comes every two seconds; the settings are written only when the name is new.
  var host = roster.FirstOrDefault(e => e.Host);
  if (host != null && joinTarget != null) JoinHelpers.NameHost(joinTarget.Address, joinTarget.Port, host.Name);
  return true;
 }

 static void SendProfile(Peer peer) {
  try { peer.Send(Kind.Profile, RosterWire.Profile(PlayerName)); } catch (Exception e) { Log.Warning("[RimCoop] Could not send the player name: " + e.Message); }
 }

 public static int HostPort => lobbyPort;
 public static string HostCode => lobbyCode;

 /// <summary>One line for the RimCoop log: traffic and send queues of each connection, game speed.</summary>
 internal static string NetStats() {
  string LinkLine(LinkStats link) =>
   ", RTT " + link.PingMs + " ms, jitter " + link.JitterMs + " ms, step acknowledgement " + link.StepAckMs + " ms, ticks behind " + link.TickBacklog
   + ", up/down " + link.SendBytesPerSecond + "/" + link.ReceiveBytesPerSecond + " B/s, queued out/in "
   + link.OutgoingFrames + "/" + link.IncomingFrames + ", probe timeouts/answers " + link.ProbesTimedOut + "/" + link.ProbesAnswered;
  string MB(long b) => (b / 1048576.0).ToString("F1", System.Globalization.CultureInfo.InvariantCulture) + " MB";
  string speed = Current.ProgramState == ProgramState.Playing && Find.TickManager != null ? ", speed " + Find.TickManager.CurTimeSpeed : "";
  if (Hosting) {
   var live = guests.Where(g => g.Connected).ToList();
   if (live.Count == 0) return lockHost != null ? ClockDiagnostic() : "";
   return "players connected: " + live.Count + speed + "\n" + ClockDiagnostic() + "\n" + string.Join("\n", live.Select(g => "\"" + NameOf(g) + "\": sent " + MB(g.BytesSent) + ", received " + MB(g.BytesReceived) + LinkLine(GuestLink(g))));
  }
  if (client != null && client.Connected) return "to host: sent " + MB(client.BytesSent) + ", received " + MB(client.BytesReceived) + LinkLine(client.MeasureLink()) + speed + (lockClient != null ? "\n" + ClockDiagnostic() : "");
  return "";
 }

 static void ClearRoster() { ClearCursors(); peerNames.Clear(); roster = new List<RosterEntry>(); lastRosterKey = ""; nextRoster = 0; HostGuestCheats = DevTools.Off; }

 /// <summary>This computer's addresses on the local network (what friends type to join).</summary>
 public static List<string> LocalAddresses() {
  // Asked for while windows are drawn, several times a frame; listing the network cards is a system call.
  if (addresses != null && (DateTime.UtcNow - addressesAt).TotalSeconds < 5) return addresses;
  addressesAt = DateTime.UtcNow;
  return addresses = ReadAddresses();
 }
 static List<string>? addresses;
 static DateTime addressesAt;

 static List<string> ReadAddresses() {
  var found = new List<string>();
  try {
   foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
    if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType == NetworkInterfaceType.Loopback) continue;
    foreach (var a in nic.GetIPProperties().UnicastAddresses) {
     if (a.Address.AddressFamily != AddressFamily.InterNetwork || IPAddress.IsLoopback(a.Address)) continue;
     string text = a.Address.ToString();
     if (text.StartsWith("169.254.", StringComparison.Ordinal) || found.Contains(text)) continue;
     found.Add(text);
    }
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Could not list network addresses: " + e.Message); }
  // Private LAN ranges first: those are what a friend on the same network types.
  return found.OrderBy(a => a.StartsWith("192.168.", StringComparison.Ordinal) ? 0 : a.StartsWith("10.", StringComparison.Ordinal) ? 1 : 2).ToList();
 }

 /// <summary>What the session is doing, in one phrase for the player.</summary>
 public enum Stage { Offline, Connecting, Retrying, Lobby, Loading, Playing }
 public static Stage CurrentStage {
  get {
   if (Hosting) return lobbyActive ? Stage.Lobby : Stage.Playing;
   if (Busy) return Stage.Connecting;
   if (client == null) return joinTarget != null ? Stage.Retrying : Stage.Offline;
   if (Lobby != null && !nativeClientLoaded && !LockstepIsGuest) return Stage.Lobby;
   return Current.ProgramState == ProgramState.Playing && (nativeClientLoaded || LockstepIsGuest) ? Stage.Playing : Stage.Loading;
  }
 }
}
}
