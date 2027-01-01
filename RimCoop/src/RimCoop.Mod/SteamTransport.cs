using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Threading;
using RimCoop.Core;
using Steamworks;
using Verse;
using Verse.Steam;

namespace RimCoop {
/// <summary>
/// Playing over Steam: no ports to open, no IP to share. Connections use Steam's peer-to-peer
/// networking (relayed through Valve's servers when a direct route is not possible). Each connection
/// is an ordered, reliable byte stream (<see cref="SteamStream"/>) carrying exactly the same frames and
/// the same handshake (session code and mod list) as a TCP connection, so the rest of the mod does not
/// know which one it uses.
///
/// While hosting, the host's Steam rich presence says so ("rimcoop" = host id and code): friends see
/// the game in their co-op window and can join with one click, or through Steam's own "Join game".
/// </summary>
internal static class SteamTransport {
 const int DataChannel = 0, ControlChannel = 1;
 const int MaxPacket = 512 * 1024;
 internal const int ChunkSize = 16 * 1024;     // what one Steam packet carries
 const int MaxQueuedBytes = 256 * 1024;        // what may wait in Steam's send queue per player
 static DateTime nextLinkReport = DateTime.MinValue;

 /// <summary>Every 5 s while data is waiting to leave, or the Steam link is not active: both ends of the stream and the Steam link, for the log.</summary>
 static void ReportLink(SteamStream s) {
  var now = DateTime.UtcNow;
  if (now < nextLinkReport) return;
  if (!SteamNetworking.GetP2PSessionState(new CSteamID(s.Remote), out P2PSessionState_t link)) return;
  long pending = s.PendingBytes;
  if (link.m_bConnectionActive != 0 && link.m_nBytesQueuedForSend == 0 && link.m_nPacketsQueuedForSend == 0 && pending == 0 && (now - s.Created).TotalSeconds > 180) return;   // the first 3 minutes of a link are always logged
  nextLinkReport = now.AddSeconds(5);
  Log.Message("[RimCoop] Steam link to " + s.Remote + ": " + (link.m_bConnectionActive != 0 ? "active" : "not active") + (link.m_bUsingRelay != 0 ? ", via Steam relay" : ", direct")
   + "; ours waiting " + pending / 1024 + " KB, handed to Steam " + s.SentBytes / 1024 + " KB, in Steam's queue " + link.m_nBytesQueuedForSend / 1024 + " KB (" + link.m_nPacketsQueuedForSend + " packets); received from them " + s.ReceivedBytes / 1024 + " KB; last error " + link.m_eP2PSessionError + ".");
 }

 // ---- Steam's networking sockets (the default) and the older P2P packets (the fallback) ----
 // A join goes through the sockets API, which has its own flow control and send buffer. The older P2P packet
 // API connected and passed the first kilobytes but delivered nothing of the colony on a Mac guest and a
 // Windows host (by the logs), so it is only the way back: a host always listens on both, and a guest whose
 // join through sockets did not connect or stalled uses P2P packets on the next try.
 const int SendReliable = 8;                     // k_nSteamNetworkingSend_Reliable
 internal const int SocketChunk = 32 * 1024;
 internal const int StallSeconds = 30;           // legacy join: no more than a header received for this long
 static HSteamListenSocket listenSocket = HSteamListenSocket.Invalid;
 static readonly ConcurrentDictionary<uint, SteamStream> byConn = new ConcurrentDictionary<uint, SteamStream>();
 static readonly ConcurrentDictionary<ulong, bool> legacyFor = new ConcurrentDictionary<ulong, bool>();   // hosts where sockets did not work: the next try uses P2P packets
 static Callback<SteamNetConnectionStatusChangedCallback_t>? connStatus;
 static DateTime nextSocketReport = DateTime.MinValue;

 static SteamNetworkingConfigValue_t[] SocketOptions() {
  var rate = new SteamNetworkingConfigValue_t(); rate.m_eValue = ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMax; rate.m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32; rate.m_val.m_int32 = 8 * 1024 * 1024;
  var min = new SteamNetworkingConfigValue_t(); min.m_eValue = ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendRateMin; min.m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32; min.m_val.m_int32 = 1024 * 1024;
  var buf = new SteamNetworkingConfigValue_t(); buf.m_eValue = ESteamNetworkingConfigValue.k_ESteamNetworkingConfig_SendBufferSize; buf.m_eDataType = ESteamNetworkingConfigDataType.k_ESteamNetworkingConfig_Int32; buf.m_val.m_int32 = 4 * 1024 * 1024;
  return new[] { rate, min, buf };
 }

 // Any Steam account can connect: each connection gets a handshake thread, so their number is limited.
 const int MaxHandshakes = 16;
 static int handshakes;
 static bool StartHandshake(SteamStream stream, Listener listener) {
  if (Interlocked.Increment(ref handshakes) > MaxHandshakes) { Interlocked.Decrement(ref handshakes); return false; }
  new Thread(() => { try { Handshake(stream, listener); } finally { Interlocked.Decrement(ref handshakes); } }) { IsBackground = true, Name = "RimCoop Steam handshake" }.Start();
  return true;
 }

 static void OnConnStatus(SteamNetConnectionStatusChangedCallback_t change) {
  try {
   var info = change.m_info;
   // A friend is connecting to our listen socket.
   if (info.m_hListenSocket != HSteamListenSocket.Invalid && change.m_eOldState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None
       && info.m_eState == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connecting) {
    var listener = hostListener;
    if (listener == null) { SteamNetworkingSockets.CloseConnection(change.m_hConn, 0, "not hosting", false); return; }
    var res = SteamNetworkingSockets.AcceptConnection(change.m_hConn);
    if (res != EResult.k_EResultOK) { SteamNetworkingSockets.CloseConnection(change.m_hConn, 0, "accept failed", false); return; }
    ulong remote = info.m_identityRemote.GetSteamID64();
    var stream = new SteamStream(remote, incoming: true) { Sockets = true, Conn = change.m_hConn };
    if (streams.TryRemove(remote, out var old)) { old.Fail("Replaced"); CloseSocket(old); }
    streams[remote] = stream;
    byConn[change.m_hConn.m_HSteamNetConnection] = stream;
    if (!StartHandshake(stream, listener)) Close(stream);
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Steam sockets: " + e.Message); }
 }

 static void CloseSocket(SteamStream s) {
  if (!s.Sockets || s.Conn == HSteamNetConnection.Invalid) return;
  byConn.TryRemove(s.Conn.m_HSteamNetConnection, out _);
  try { SteamNetworkingSockets.CloseConnection(s.Conn, 0, "closed", true); } catch { }   // linger: what is queued still goes out
 }

 /// <summary>One pass over the sockets streams: connection state, what arrived, what waits to leave.</summary>
 static bool PumpSockets() {
  bool busy = false;
  foreach (var s in streams.Values) {
   if (!s.Sockets || s.Conn == HSteamNetConnection.Invalid) continue;
   if (!SteamNetworkingSockets.GetConnectionInfo(s.Conn, out SteamNetConnectionInfo_t info)) { s.Fail("The Steam connection is gone"); continue; }
   var state = info.m_eState;
   bool up = state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_Connected;
   bool ended = state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer || state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ProblemDetectedLocally || state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_None;
   if (up || ended) {
    var ptrs = new IntPtr[32];
    int n;
    while ((n = SteamNetworkingSockets.ReceiveMessagesOnConnection(s.Conn, ptrs, ptrs.Length)) > 0) {
     for (int i = 0; i < n; i++) {
      var m = SteamNetworkingMessage_t.FromIntPtr(ptrs[i]);
      var copy = new byte[m.m_cbSize];
      Marshal.Copy(m.m_pData, copy, 0, copy.Length);
      SteamNetworkingMessage_t.Release(ptrs[i]);
      s.Receive(copy);
     }
     busy = true;
    }
   }
   if (ended) {
    s.Fail(state == ESteamNetworkingConnectionState.k_ESteamNetworkingConnectionState_ClosedByPeer ? "The other player closed the connection" : "Steam could not reach the other player (reason " + info.m_eEndReason + ")");
    CloseSocket(s);
    continue;
   }
   WatchJoin(s);
   if (!up) continue;
   while (s.PeekOutgoing(out var data)) {
    var pin = GCHandle.Alloc(data, GCHandleType.Pinned);
    EResult res;
    try { res = SteamNetworkingSockets.SendMessageToConnection(s.Conn, pin.AddrOfPinnedObject(), (uint)data.Length, SendReliable, out _); }
    finally { pin.Free(); }
    if (res == EResult.k_EResultOK) { s.DropOutgoing(); s.CountSent(data.Length); busy = true; }
    else if (res == EResult.k_EResultLimitExceeded) break;      // Steam's send buffer is full: the rest waits
    else { s.Fail("Steam refused to send (" + res + ")"); break; }
   }
   ReportSocket(s, info);
  }
  return busy;
 }

 static void ReportSocket(SteamStream s, SteamNetConnectionInfo_t info) {
  var now = DateTime.UtcNow;
  if (now < nextSocketReport || (now - s.Created).TotalSeconds > 180) return;
  nextSocketReport = now.AddSeconds(5);
  var st = new SteamNetConnectionRealTimeStatus_t();
  var lanes = new SteamNetConnectionRealTimeLaneStatus_t();
  if (SteamNetworkingSockets.GetConnectionRealTimeStatus(s.Conn, ref st, 0, ref lanes) != EResult.k_EResultOK) return;
  Log.Message("[RimCoop] Steam sockets to " + s.Remote + ": ping " + st.m_nPing + " ms, " + ((uint)info.m_idPOPRelay != 0 ? "via Steam relay" : "direct")
   + ", out " + (int)st.m_flOutBytesPerSec / 1024 + " KB/s, in " + (int)st.m_flInBytesPerSec / 1024 + " KB/s; ours waiting " + s.PendingBytes / 1024 + " KB, in Steam's buffer " + st.m_cbPendingReliable / 1024 + " KB, unacknowledged " + st.m_cbSentUnackedReliable / 1024 + " KB; received " + s.ReceivedBytes / 1024 + " KB.");
 }

 /// <summary>A join that got no more than a header for 30 s after the welcome goes the other way on the next try.</summary>
 static void WatchJoin(SteamStream s) {
  if (s.Incoming || !s.Handshaken || s.StalledChecked) return;
  double waited = (DateTime.UtcNow - s.WelcomeAt).TotalSeconds;
  if (waited < StallSeconds) return;
  long got = s.ReceivedBytes - s.ReceivedAtWelcome;
  // Heartbeats arriving mean the link delivers: the host may still be saving a large colony, so wait longer.
  if (got <= 16 * 1024 && got >= 256 && waited < StallSeconds * 5) return;
  s.StalledChecked = true;
  if (got > 16 * 1024) return;
  if (s.Sockets) legacyFor[s.Remote] = true; else legacyFor.TryRemove(s.Remote, out _);
  Log.Message("[RimCoop] Steam " + (s.Sockets ? "sockets" : "P2P packets") + " from " + s.Remote + " stalled (" + (s.ReceivedBytes - s.ReceivedAtWelcome) + " bytes in " + StallSeconds + " s after the welcome); the next try goes through " + (s.Sockets ? "P2P packets." : "sockets."));
  s.Fail("Steam delivered no data; trying the other way");
 }

 internal const string AddressPrefix = "steam:";
 const string PresenceKey = "rimcoop";
 const string StateKey = "rimcoop_state";       // what the player is doing; each viewer words it in their own language

 internal static bool Available { get { try { return SteamManager.Initialized; } catch { return false; } } }

 static readonly ConcurrentDictionary<ulong, SteamStream> streams = new ConcurrentDictionary<ulong, SteamStream>();
 static volatile Listener? hostListener;
 static bool hostAdvertised;
 static string? publishedStatus;
 static float nextPresenceUpdate;
 static ulong connectingTo;
 static Thread? pump;
 static int pumpRunning;
 // The pump calls Steam from its own thread; it must be out of Steam before the game shuts Steam down,
 // or the process crashes on exit.
 static volatile bool stopping;
 static readonly object pumpLock = new object();
 static bool callbacksMade;
 static Callback<P2PSessionRequest_t>? sessionRequest;
 static Callback<P2PSessionConnectFail_t>? sessionFail;
 static Callback<GameRichPresenceJoinRequested_t>? joinRequested;

 internal static ulong MyId => Available ? SteamUser.GetSteamID().m_SteamID : 0;
 internal static string MyName => Available ? SteamFriends.GetPersonaName() : "";

 /// <summary>Called on the game thread (callbacks are delivered by the game's own SteamAPI.RunCallbacks).</summary>
 internal static void EnsureStarted() {
  if (!callbacksMade) {
   callbacksMade = true;
   sessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
   sessionFail = Callback<P2PSessionConnectFail_t>.Create(OnSessionFail);
   connStatus = Callback<SteamNetConnectionStatusChangedCallback_t>.Create(OnConnStatus);
   joinRequested = Callback<GameRichPresenceJoinRequested_t>.Create(OnJoinRequested);
  }
  if (Interlocked.Exchange(ref pumpRunning, 1) == 0) {
   pump = new Thread(Pump) { IsBackground = true, Name = "RimCoop Steam" };
   pump.Start();
   UnityEngine.Application.quitting += Shutdown;
  }
 }

 // ---- hosting ----

 /// <summary>Who sees the session in Steam: friends join at once (the code is in the presence), friends see it but
 /// the host lets each one in, or nobody sees it and only invited friends can join.</summary>
 internal const int VisibleJoin = 0, VisibleAsk = 1, InviteOnly = 2;

 internal static void StartHosting(Listener listener, int visibility = VisibleJoin) {
  if (!Available) return;
  EnsureStarted();
  hostListener = listener;
  try {
   if (listenSocket == HSteamListenSocket.Invalid) {
    SteamNetworkingUtils.InitRelayNetworkAccess();
    var options = SocketOptions();
    listenSocket = SteamNetworkingSockets.CreateListenSocketP2P(0, options.Length, options);
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Steam sockets listener: " + e.Message); }
  hostAdvertised = visibility != InviteOnly;
  string me = MyId.ToString(CultureInfo.InvariantCulture);
  if (hostAdvertised) {
   string code = visibility == VisibleJoin ? listener.Token : "";
   SteamFriends.SetRichPresence(PresenceKey, me + "|" + code);
   SteamFriends.SetRichPresence("connect", "+rimcoop " + me + (code.Length > 0 ? " " + code : ""));
  }
  Log.Message("[RimCoop] Steam: hosting (" + MyName + "), " + (visibility == VisibleJoin ? "friends can join" : visibility == VisibleAsk ? "friends see the session, the host lets them in" : "invited friends only") + ".");
 }

 internal static void StopHosting() {
  hostListener = null;
  try { if (listenSocket != HSteamListenSocket.Invalid) SteamNetworkingSockets.CloseListenSocket(listenSocket); } catch { }
  listenSocket = HSteamListenSocket.Invalid;
  if (hostAdvertised && Available) {
   try {
    SteamFriends.SetRichPresence(PresenceKey, "");
    SteamFriends.SetRichPresence("connect", "");
   } catch { }
  }
  hostAdvertised = false;
  foreach (var s in streams.Values.ToList()) if (s.Incoming) { s.Fail("Host stopped"); CloseSocket(s); }
 }

 // The status key is shown in Steam's game info. Friend-list text via steam_display
 // requires a localization token registered by the owner of the RimWorld App ID.
 internal static void UpdatePresence() {
  float now = UnityEngine.Time.realtimeSinceStartup;
  if (stopping || now < nextPresenceUpdate) return;
  nextPresenceUpdate = now + 1f;
  if (!Available) {
   publishedStatus = null;
   return;
  }

  string? key = null;
  if (RimCoopSettings.Current.allowSteam) {
   if (Session.Hosting) {
    if (hostAdvertised) key = Session.LobbyActive ? "SteamPresence.HostLobby" : "SteamPresence.HostColony";
   } else if (Session.Connected) {
    switch (Session.CurrentStage) {
     case Session.Stage.Lobby: key = "SteamPresence.GuestLobby"; break;
     case Session.Stage.Loading: key = "SteamPresence.GuestLoading"; break;
     case Session.Stage.Playing: key = "SteamPresence.GuestColony"; break;
    }
   } else if (Session.CurrentStage == Session.Stage.Offline && Current.ProgramState == ProgramState.Playing) {
    key = "SteamPresence.Solo";
   }
  }

  string? status = key == null ? null : CoopUi.T(key);
  if (status == publishedStatus) return;
  try {
   string state = key == null ? "" : key.Substring("SteamPresence.".Length);
   if (SteamFriends.SetRichPresence(StateKey, state) && SteamFriends.SetRichPresence("status", status ?? "")) publishedStatus = status;
  } catch (Exception e) {
   Log.WarningOnce("[RimCoop] Steam rich presence: " + e.Message, 0x52435354);
  }
 }

 /// <summary>Invites a friend through Steam (a message with a "Join" button).</summary>
 internal static bool Invite(ulong friend) {
  var listener = hostListener;
  if (!Available || listener == null) return false;
  return SteamFriends.InviteUserToGame(new CSteamID(friend), "+rimcoop " + MyId.ToString(CultureInfo.InvariantCulture) + " " + listener.Token);
 }

 static void OnSessionRequest(P2PSessionRequest_t request) {
  ulong remote = request.m_steamIDRemote.m_SteamID;
  // Anyone may knock while this player hosts (the session code and the mod list are checked next);
  // a joining player accepts only the host it is connecting to.
  if (hostListener != null || remote == connectingTo || streams.ContainsKey(remote)) SteamNetworking.AcceptP2PSessionWithUser(request.m_steamIDRemote);
 }

 /// <summary>The player gave up while still joining: the stream closes, so the host sees them gone.</summary>
 internal static void CancelJoin() { ulong host = connectingTo; if (host == 0) return; if (streams.TryGetValue(host, out var s)) Close(s); else connectingTo = 0; }

 static void OnSessionFail(P2PSessionConnectFail_t failure) {
  if (streams.TryGetValue(failure.m_steamIDRemote.m_SteamID, out var s)) s.Fail("Steam could not reach the other player (error " + failure.m_eP2PSessionError + ")");
 }

 // ---- joining ----

 /// <summary>Connects to a host by Steam id; runs on a worker thread like the TCP connect.</summary>
 internal static Peer Connect(ulong host, string token, string fingerprint) {
  if (!Available) throw new IOException("Steam is not running");
  connectingTo = host;
  var stream = new SteamStream(host, incoming: false);
  if (streams.TryRemove(host, out var old)) old.Fail("Replaced");
  streams[host] = stream;
  try {
   if (!legacyFor.ContainsKey(host)) {
    SteamNetworkingUtils.InitRelayNetworkAccess();
    var options = SocketOptions();
    var identity = new SteamNetworkingIdentity();
    identity.SetSteamID64(host);
    var conn = SteamNetworkingSockets.ConnectP2P(ref identity, 0, options.Length, options);
    if (conn == HSteamNetConnection.Invalid) throw new IOException("Steam refused to open a connection");
    stream.Sockets = true; stream.Conn = conn;
    byConn[conn.m_HSteamNetConnection] = stream;
    Log.Message("[RimCoop] Joining " + host + " through Steam sockets.");
   }
   stream.ReadTimeout = 20000;   // the first route through Steam's relays can take several seconds
   Wire.Write(stream, new Frame { Kind = Kind.Hello, Sequence = 1, Payload = Wire.Hello(token, fingerprint) });
   var reply = Wire.Read(stream);
   if (reply.Kind == Kind.Pending && reply.Sequence == 1) {
    Listener.AwaitingApproval = true;
    try { stream.ReadTimeout = Listener.ApprovalWaitMs; reply = Wire.Read(stream); }
    finally { Listener.AwaitingApproval = false; stream.ReadTimeout = 20000; }
   }
   if (reply.Kind == Kind.Error && reply.Sequence == 1) { var refusal = Wire.ReadRefusal(reply.Payload); if (refusal.Code == Wire.RefuseMods) Wire.ReadSettingsFrames(stream, refusal); throw refusal; }
   if (reply.Kind != Kind.Welcome || reply.Sequence != 1) throw new JoinRefusedException(Wire.RefuseHandshake, "", Array.Empty<byte>());
   stream.MarkWelcome();
   return new Peer(stream, () => Close(stream));
  } catch (TimeoutException) {
   if (stream.Sockets) { legacyFor[host] = true; Log.Message("[RimCoop] The host did not answer through Steam sockets; the next try uses P2P packets."); }
   Close(stream); throw new IOException("The host did not answer through Steam");
  }
  catch { Close(stream); throw; }
 }

 /// <summary>"steam:&lt;id&gt;" as typed or picked from the friends list.</summary>
 internal static bool TryParseAddress(string address, out ulong id) {
  id = 0;
  return address.StartsWith(AddressPrefix, StringComparison.OrdinalIgnoreCase) && ulong.TryParse(address.Substring(AddressPrefix.Length).Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out id);
 }

 /// <summary>Steam's "Join game" (friends list or an invite) while the game runs.</summary>
 static void OnJoinRequested(GameRichPresenceJoinRequested_t request) => JoinFromConnectString(request.m_rgchConnect);

 /// <summary>"+rimcoop &lt;hostId&gt; &lt;code&gt;" from Steam (also on the command line when Steam starts the game).</summary>
 internal static bool JoinFromConnectString(string? text) {
  if (string.IsNullOrEmpty(text)) return false;
  var parts = text!.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
  int at = Array.IndexOf(parts, "+rimcoop");
  if (at < 0 || at + 1 >= parts.Length || !ulong.TryParse(parts[at + 1], NumberStyles.Integer, CultureInfo.InvariantCulture, out ulong host)) return false;
  // Without a code (the host lets friends in by hand) the host is asked when this player knocks.
  PendingJoin = (host, at + 2 < parts.Length ? parts[at + 2] : "");
  return true;
 }

 /// <summary>A join asked for by Steam, carried out by the co-op window or the main menu when it can.</summary>
 internal static (ulong host, string code)? PendingJoin;

 // ---- friends ----

 internal sealed class Friend { public ulong Id; public string Name = ""; public bool Hosting; public string Code = ""; public bool InRimWorld; public string State = ""; }

 /// <summary>Steam friends, those hosting a co-op session first.</summary>
 internal static List<Friend> Friends() {
  var list = new List<Friend>();
  if (!Available) return list;
  EnsureStarted();
  try {
   int n = SteamFriends.GetFriendCount(EFriendFlags.k_EFriendFlagImmediate);
   var app = SteamUtils.GetAppID();
   for (int i = 0; i < n; i++) {
    var id = SteamFriends.GetFriendByIndex(i, EFriendFlags.k_EFriendFlagImmediate);
    var f = new Friend { Id = id.m_SteamID, Name = SteamFriends.GetFriendPersonaName(id) };
    if (SteamFriends.GetFriendGamePlayed(id, out FriendGameInfo_t game)) f.InRimWorld = game.m_gameID.AppID() == app;
    var presence = SteamFriends.GetFriendRichPresence(id, PresenceKey);
    int bar = presence?.IndexOf('|') ?? -1;
    if (bar > 0 && f.InRimWorld) { f.Hosting = true; f.Code = presence!.Substring(bar + 1); }
    if (f.InRimWorld) f.State = SteamFriends.GetFriendRichPresence(id, StateKey) ?? "";
    list.Add(f);
   }
  } catch (Exception e) { Log.Warning("[RimCoop] Steam friends: " + e.Message); }
  return list.OrderByDescending(f => f.Hosting).ThenByDescending(f => f.InRimWorld).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).ToList();
 }

 // ---- the packet pump (worker thread) ----

 static void Pump() {
  var buffer = new byte[MaxPacket];
  while (!stopping) {
   bool busy = false;
   lock (pumpLock)
   try {
    if (stopping) return;
    if (!Available) { busy = false; goto idle; }
    while (SteamNetworking.IsP2PPacketAvailable(out uint size, DataChannel)) {
     if (size > buffer.Length) buffer = new byte[size];
     if (!SteamNetworking.ReadP2PPacket(buffer, size, out uint read, out CSteamID remote, DataChannel)) break;
     busy = true;
     Deliver(remote.m_SteamID, buffer, (int)read);
    }
    while (SteamNetworking.IsP2PPacketAvailable(out uint size, ControlChannel)) {
     var control = new byte[Math.Max(1, (int)size)];
     if (!SteamNetworking.ReadP2PPacket(control, size, out _, out CSteamID remote, ControlChannel)) break;
     busy = true;
     if (streams.TryGetValue(remote.m_SteamID, out var s)) s.Fail("The other player closed the connection");
    }
    foreach (var s in streams.Values) {
     if (s.Sockets) continue;
     WatchJoin(s);
     // Steam P2P keeps what is sent in its own queue and delivers it at the speed of the link. Pushing a
     // whole colony (megabytes) into it at once left the other player with no data at all for minutes, so
     // hand it more only while its queue is short.
     while (s.PeekOutgoing(out var data)) {
      if (SteamNetworking.GetP2PSessionState(new CSteamID(s.Remote), out P2PSessionState_t link) && link.m_nBytesQueuedForSend > MaxQueuedBytes) break;
      s.DropOutgoing();
      s.CountSent(data.Length);
      busy = true;
      if (!SteamNetworking.SendP2PPacket(new CSteamID(s.Remote), data, (uint)data.Length, EP2PSend.k_EP2PSendReliable, DataChannel)) { s.Fail("Steam refused to send"); break; }
     }
     ReportLink(s);
    }
    if (PumpSockets()) busy = true;
   } catch (Exception e) { Log.Warning("[RimCoop] Steam pump: " + e.Message); Thread.Sleep(100); }
   idle:
   if (!busy) Thread.Sleep(Available ? 2 : 200);
  }
 }

 /// <summary>Stops the pump and waits until it is out of Steam (game exit, before Steam shuts down).</summary>
 internal static void Shutdown() {
  stopping = true;
  lock (pumpLock) { }
 }

 static void Deliver(ulong remote, byte[] buffer, int count) {
  if (!streams.TryGetValue(remote, out var stream)) {
   var listener = hostListener;
   if (listener == null) return;          // not hosting: data from strangers is dropped
   stream = new SteamStream(remote, incoming: true);
   if (!streams.TryAdd(remote, stream)) stream = streams[remote];
   else if (!StartHandshake(stream, listener)) { Close(stream); return; }
  }
  var copy = new byte[count];
  Buffer.BlockCopy(buffer, 0, copy, 0, count);
  stream.Receive(copy);
 }

 /// <summary>The same check as the TCP listener: session code and mod list, then Welcome.</summary>
 static void Handshake(SteamStream stream, Listener listener) {
  try {
   stream.ReadTimeout = 10000;
   bool admitted = listener.Admit(stream, "Steam", stream.Remote);
   if (!admitted) {
    Thread.Sleep(listener.ModSettingsFrames.Count > 0 ? 6000 : 1500);   // let the reason (and the host's settings) reach the other player
    Close(stream);
    return;
   }
   ulong remote = stream.Remote;
   var guest = new Peer(stream, () => Close(stream)) { GuestKey = listener.TakeKey(stream), Source = "steam:" + remote };
   listener.Adopt(guest);   // a refused guest is told why; disposing it closes the Steam stream
  } catch { Close(stream); }
 }

 /// <summary>
 /// Closes one connection. A player who comes back quickly already has a new stream under the same Steam id
 /// while the old one is still being closed: only the stream itself is taken off the list, never its successor.
 /// </summary>
 static void Close(SteamStream s) {
  ulong remote = s.Remote;
  bool current = ((ICollection<KeyValuePair<ulong, SteamStream>>)streams).Remove(new KeyValuePair<ulong, SteamStream>(remote, s));
  s.Fail("Closed");
  CloseSocket(s);
  if (!current && streams.ContainsKey(remote)) return;   // replaced: the Steam id belongs to the new connection now
  if (remote == connectingTo) connectingTo = 0;
  if (!Available) return;
  try {
   if (s.Sockets) return;
   SteamNetworking.SendP2PPacket(new CSteamID(remote), new byte[] { 0 }, 1, EP2PSend.k_EP2PSendReliable, ControlChannel);
   // Task.Delay is held by the runtime until it fires; a Timer nobody keeps could be collected before.
   System.Threading.Tasks.Task.Delay(1000).ContinueWith(_ => { try { if (streams.ContainsKey(remote) || connectingTo == remote) return; SteamNetworking.CloseP2PSessionWithUser(new CSteamID(remote)); } catch { } });
  } catch { }
 }
}

/// <summary>An ordered, reliable byte stream over Steam P2P packets to one player.</summary>
internal sealed class SteamStream : Stream {
 internal readonly ulong Remote;
 internal readonly bool Incoming;
 readonly Queue<byte[]> received = new Queue<byte[]>();
 byte[]? current; int offset;
 readonly ConcurrentQueue<byte[]> outgoing = new ConcurrentQueue<byte[]>();
 volatile string? error;
 int readTimeout = 30000;

 internal SteamStream(ulong remote, bool incoming) { Remote = remote; Incoming = incoming; }

 internal void Receive(byte[] data) {
  Interlocked.Add(ref receivedBytes, data.Length);
  lock (received) {
   // The game reads a bounded amount; a sender that keeps pushing past it is cut off rather than kept in memory.
   if (queuedBytes + data.Length > MaxReceivedBytes) { error ??= "The other player sends faster than this game reads"; Monitor.PulseAll(received); return; }
   queuedBytes += data.Length; received.Enqueue(data); Monitor.PulseAll(received);
  }
 }
 const long MaxReceivedBytes = 48 * 1024 * 1024;
 long queuedBytes;
 internal bool PeekOutgoing(out byte[] data) => outgoing.TryPeek(out data!);
 internal void DropOutgoing() => outgoing.TryDequeue(out _);
 internal readonly DateTime Created = DateTime.UtcNow;
 internal bool Sockets;
 internal HSteamNetConnection Conn = HSteamNetConnection.Invalid;
 internal bool Handshaken, StalledChecked;
 internal DateTime WelcomeAt;
 internal long ReceivedAtWelcome;
 internal void MarkWelcome() { WelcomeAt = DateTime.UtcNow; ReceivedAtWelcome = ReceivedBytes; Handshaken = true; }
 long pendingBytes, sentBytes, receivedBytes;
 internal long PendingBytes => Interlocked.Read(ref pendingBytes);
 internal long SentBytes => Interlocked.Read(ref sentBytes);
 internal long ReceivedBytes => Interlocked.Read(ref receivedBytes);
 internal void CountSent(int n) { Interlocked.Add(ref pendingBytes, -n); Interlocked.Add(ref sentBytes, n); }
 internal void Fail(string reason) { if (error == null) error = reason; lock (received) Monitor.PulseAll(received); }

 public override int Read(byte[] buffer, int index, int count) {
  lock (received) {
   var deadline = DateTime.UtcNow.AddMilliseconds(readTimeout);
   while (current == null || offset >= current.Length) {
    if (received.Count > 0) { current = received.Dequeue(); queuedBytes -= current.Length; offset = 0; continue; }
    if (error != null) throw new IOException(error);
    var left = deadline - DateTime.UtcNow;
    if (left <= TimeSpan.Zero) throw new TimeoutException("No data from the other player for " + readTimeout / 1000 + " s");
    Monitor.Wait(received, left);
   }
   int n = Math.Min(count, current.Length - offset);
   Buffer.BlockCopy(current, offset, buffer, index, n);
   offset += n;
   return n;
  }
 }

 // As a socket does, a write waits while the link is behind: the connection's own queue and its limits then see it,
 // instead of a whole colony piling up here. Writers are the connection's thread and the joining thread, never the
 // thread that sends the packets (SteamTransport.Pump).
 const long MaxPendingBytes = 1024 * 1024;

 public override void Write(byte[] buffer, int index, int count) {
  var waited = System.Diagnostics.Stopwatch.StartNew();
  long left = long.MaxValue;
  while (error == null && PendingBytes > MaxPendingBytes) {
   if (PendingBytes < left) { left = PendingBytes; waited.Restart(); }
   else if (waited.ElapsedMilliseconds > 60000) Fail("The other player does not receive");
   Thread.Sleep(5);
  }
  if (error != null) throw new IOException(error);
  // Wire writes a frame as a few small writes; they are sent as they come (Steam keeps their order).
  int chunk = Sockets ? SteamTransport.SocketChunk : SteamTransport.ChunkSize;
  for (int at = 0; at < count; at += chunk) {
   int n = Math.Min(chunk, count - at);
   var copy = new byte[n];
   Buffer.BlockCopy(buffer, index + at, copy, 0, n);
   Interlocked.Add(ref pendingBytes, n);
   outgoing.Enqueue(copy);
  }
 }

 public override bool CanTimeout => true;
 public override int ReadTimeout { get => readTimeout; set => readTimeout = value; }
 public override bool CanRead => true;
 public override bool CanWrite => true;
 public override bool CanSeek => false;
 public override long Length => throw new NotSupportedException();
 public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
 public override void Flush() { }
 public override long Seek(long o, SeekOrigin s) => throw new NotSupportedException();
 public override void SetLength(long v) => throw new NotSupportedException();
}
}

namespace RimCoop {
/// <summary>Joins asked for by Steam ("Join game", an invitation, or the game started by Steam with a connect string).</summary>
internal static class SteamJoins {
 static bool commandLineRead;
 static float toldAt = -100f;

 internal static void Update() {
  try {
   // Callbacks are made on the game thread, and the packet pump runs whenever Steam does.
   Session.ShowPendingNotice();
   Session.ShowTakeoverOffer();
   if (SteamTransport.Available) SteamTransport.EnsureStarted();
   SteamTransport.UpdatePresence();
   if (!commandLineRead) {
    commandLineRead = true;
    SteamTransport.JoinFromConnectString(string.Join(" ", Environment.GetCommandLineArgs()));
   }
   var pending = SteamTransport.PendingJoin;
   if (pending == null) return;
   if (Current.ProgramState == ProgramState.Playing) {
    // Joining replaces the colony on screen: the player goes to the main menu first.
    if (UnityEngine.Time.realtimeSinceStartup - toldAt > 30f) { toldAt = UnityEngine.Time.realtimeSinceStartup; Messages.Message(CoopUi.T("SteamJoinFromMenu"), RimWorld.MessageTypeDefOf.CautionInput, false); }
    return;
   }
   if (Current.ProgramState != ProgramState.Entry || LongEventHandler.AnyEventNowOrWaiting) return;
   SteamTransport.PendingJoin = null;
   if (Session.Hosting) return;
   Session.Join(SteamTransport.AddressPrefix + pending.Value.host.ToString(CultureInfo.InvariantCulture), 0, pending.Value.code);
   if (!Find.WindowStack.IsOpen<CoopMenuWindow>()) Find.WindowStack.Add(new CoopMenuWindow(join: true));
  } catch (Exception e) { SteamTransport.PendingJoin = null; Log.Warning("[RimCoop] Steam join: " + e.Message); }
 }
}

/// <summary>The game shuts Steam down on exit: the pump stops first.</summary>
[HarmonyLib.HarmonyPatch]
static class SteamShutdownPatch {
 static System.Reflection.MethodBase? TargetMethod() => HarmonyLib.AccessTools.Method(typeof(SteamManager), "ShutdownSteam");
 static bool Prepare() => TargetMethod() != null;
 static void Prefix() => SteamTransport.Shutdown();
}
}
