using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Security.Cryptography;
using RimCoop.Core;
using Steamworks;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// Who may enter the host's session. Every player has a permanent key (made once, kept in the RimCoop settings)
/// and sends it with its name when joining. A player the host let in once is remembered: with "known players
/// enter without the code" on, it comes back with one click. With "ask before a new player enters" on, the host
/// gets a window for every new player (and for a player knocking without the code) and decides; the player
/// waits at the door meanwhile.
/// </summary>
internal static class HostAdmission {
 const int MaxKnown = 64;

 sealed class Known { public string Key = "", Name = ""; public long Ticks; }

 static List<Known>? known;
 // Read by the admitting threads; replaced (never changed) on the game thread.
 static volatile HashSet<string> knownKeys = new HashSet<string>(StringComparer.Ordinal);

 static List<Known> KnownList {
  get {
   if (known != null) return known;
   known = new List<Known>();
   foreach (var line in (RimCoopSettings.Current.knownGuests ?? "").Split('\n')) {
    var p = line.Split('|');
    if (p.Length < 3 || p[0].Length == 0 || known.Any(k => k.Key == p[0])) continue;
    known.Add(new Known { Key = p[0], Name = p[1], Ticks = long.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out long t) ? t : 0 });
   }
   knownKeys = new HashSet<string>(known.Select(k => k.Key), StringComparer.Ordinal);
   return known;
  }
 }

 internal static int KnownCount => KnownList.Count;

 static void SaveKnown() {
  RimCoopSettings.Current.knownGuests = string.Join("\n", KnownList.Take(MaxKnown).Select(k => k.Key + "|" + k.Name.Replace("|", "/").Replace("\n", " ") + "|" + k.Ticks.ToString(CultureInfo.InvariantCulture)));
  knownKeys = new HashSet<string>(KnownList.Select(k => k.Key), StringComparer.Ordinal);
  try { RimCoopSettings.Current.Write(); } catch { }
 }

 internal static void ForgetAll() { KnownList.Clear(); SaveKnown(); }

 /// <summary>A removed player is a stranger again: no code-free entry in later sessions.</summary>
 internal static void Forget(string key) { if (KnownList.RemoveAll(k => k.Key == key) > 0) SaveKnown(); }

 // ---- host ----

 internal static void Attach(Listener server) {
  _ = KnownList;
  server.IsKnown = key => knownKeys.Contains(key);
  Apply(server);
 }

 // Automatic test hosts (qa/run.sh) have nobody to answer the question; the manual test host (--manual) does.
 static readonly bool unattended = GenCommandLine.CommandLineArgPassed("rimcoopautohost") || GenCommandLine.CommandLineArgPassed("rimcoopqasetuphost");

 static void Apply(Listener server) {
  var s = RimCoopSettings.Current;
  server.AutoAdmitKnown = s.autoAdmitKnown;
  server.AskNew = s.askNewGuests && !unattended;
 }

 /// <summary>Every frame while hosting: settings changed in the window apply at once, let-in players are
 /// remembered, and players at the door get the host's window.</summary>
 internal static void Tick(Listener server) {
  Apply(server);
  bool changed = false;
  while (server.Admitted.TryDequeue(out var guest)) {
   var list = KnownList;
   list.RemoveAll(k => k.Key == guest.key);
   list.Insert(0, new Known { Key = guest.key, Name = RosterWire.CleanName(guest.name), Ticks = DateTime.UtcNow.Ticks });
   changed = true;
  }
  if (changed) { if (KnownList.Count > MaxKnown) KnownList.RemoveRange(MaxKnown, KnownList.Count - MaxKnown); SaveKnown(); }
  while (server.Requests.TryDequeue(out var request)) {
   if (request.Answered) continue;
   CoopLog.Write("NET", "Player at the door: " + Describe(request) + (request.CodeOk ? " (right room code)" : " (no room code)") + "; asking the host.");
   Find.WindowStack.Add(new Dialog_JoinRequest(request, server.AskTimeoutMs / 1000f));
  }
 }

 /// <summary>The name the host sees: through Steam the Steam name, with the RimCoop name in brackets when it differs.</summary>
 internal static string Describe(JoinRequest r) {
  string nick = RosterWire.CleanName(r.Name);
  if (r.SteamId != 0) {
   string steam = "";
   try { if (SteamTransport.Available) steam = RosterWire.CleanName(SteamFriends.GetFriendPersonaName(new CSteamID(r.SteamId))); } catch { }
   if (steam.Length > 0 && steam != "[unknown]") return nick.Length > 0 && !nick.Equals(steam, StringComparison.Ordinal) ? steam + " (" + nick + ")" : steam;
  }
  return nick.Length > 0 ? nick : T("Admit.NoName");
 }

 // ---- guest ----

 /// <summary>Before connecting: this player's key for that host and name go with the handshake. The key kept in
 /// the settings is never sent: each host gets its own, so one host cannot enter another as this player.</summary>
 internal static void PrepareHello(string host) {
  var s = RimCoopSettings.Current;
  if (string.IsNullOrEmpty(s.guestKey)) {
   using var rng = RandomNumberGenerator.Create();
   var bytes = new byte[16]; rng.GetBytes(bytes);
   s.guestKey = string.Concat(bytes.Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
   try { s.Write(); } catch { }
  }
  using (var mac = new HMACSHA256(System.Text.Encoding.ASCII.GetBytes(s.guestKey)))
   Wire.LocalGuestKey = string.Concat(mac.ComputeHash(System.Text.Encoding.UTF8.GetBytes("host:" + host.ToLowerInvariant())).Take(16).Select(b => b.ToString("x2", CultureInfo.InvariantCulture)));
  Wire.LocalGuestName = Session.PlayerName;
 }
}

/// <summary>The host's question: a player wants to join. Closes by itself when the player gives up waiting.</summary>
internal sealed class Dialog_JoinRequest : Window {
 readonly JoinRequest request;
 readonly float timeout;
 readonly string who;

 internal Dialog_JoinRequest(JoinRequest request, float timeoutSeconds) {
  this.request = request;
  timeout = timeoutSeconds;
  who = HostAdmission.Describe(request);
  doCloseX = false; doCloseButton = false; forcePause = false; absorbInputAroundWindow = false;
  closeOnClickedOutside = false; closeOnAccept = false; closeOnCancel = false; preventCameraMotion = false;
  layer = WindowLayer.Super;
 }

 public override Vector2 InitialSize => new Vector2(460f, 230f);

 /// <summary>Hosting stops: nobody is left to be let in.</summary>
 internal void Dismiss() { if (!request.Answered) request.Answer(false); Close(false); }

 public override void DoWindowContents(Rect rect) {
  // Counted from when the player knocked: the window may open later (a loading screen).
  float left = timeout - (float)(DateTime.UtcNow - request.Asked).TotalSeconds;
  if (request.Answered || left <= 0f) { if (!request.Answered) request.Answer(false); Close(false); return; }
  Text.Font = GameFont.Medium;
  Widgets.Label(new Rect(rect.x, rect.y, rect.width, 34f), T("Admit.Title"));
  Text.Font = GameFont.Small;
  float y = rect.y + 40f;
  string where = request.SteamId != 0 ? T("Admit.ViaSteam") : T("Admit.ViaIp", request.Where.Length > 0 ? request.Where : "?");
  string text = T("Admit.Text", who.Colorize(Accent), where) + "\n" + T(request.CodeOk ? "Admit.WithCode" : "Admit.NoCode");
  float h = Text.CalcHeight(text, rect.width);
  Widgets.Label(new Rect(rect.x, y, rect.width, h), text);
  y += h + 6f;
  GUI.color = Subtle;
  Widgets.Label(new Rect(rect.x, y, rect.width, 24f), T("Admit.Countdown", Mathf.CeilToInt(left)));
  GUI.color = Color.white;
  float bw = (rect.width - 10f) / 2f, by = rect.yMax - 38f;
  if (Widgets.ButtonText(new Rect(rect.x, by, bw, 38f), T("Admit.Allow"))) { request.Answer(true); CoopLog.Write("NET", "The host let in " + who + "."); Close(); }
  if (Widgets.ButtonText(new Rect(rect.x + bw + 10f, by, bw, 38f), T("Admit.Deny"))) { request.Answer(false); CoopLog.Write("NET", "The host did not let in " + who + "."); Close(); }
 }
}
}
