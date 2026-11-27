using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Where everyone is while the colony is set up. A guest tells the host (Kind.LobbyStatus, a short text
/// "world=…\ntile=…") whether its copy of the planet is ready and which tile it has selected on the
/// starting site page. The host shows who is still generating the planet (and asks the host to wait for
/// them on the site page), and sends every player's selected tile in the lobby state (LobbyState.Marks):
/// each player sees the others' tiles on the planet as coloured rings with names.
/// </summary>
public static partial class Session {
 sealed class GuestSetup { public string World = ""; public int Tile = -1; }
 static readonly Dictionary<Peer, GuestSetup> guestSetup = new Dictionary<Peer, GuestSetup>();

 /// <summary>Host: a guest's setup status.</summary>
 static bool HostHandleLobbyStatus(Peer peer, RimCoop.Core.Frame frame) {
  if (frame.Kind != Kind.LobbyStatus) return false;
  string text;
  try { text = LobbyWire.Chat(frame.Payload); } catch { peer.Dispose(); return true; }
  if (!guestSetup.TryGetValue(peer, out var g)) guestSetup[peer] = g = new GuestSetup();
  foreach (var line in text.Split('\n')) {
   int eq = line.IndexOf('=');
   if (eq <= 0) continue;
   string key = line.Substring(0, eq), value = line.Substring(eq + 1);
   if (key == "world") g.World = value.Length > 16 ? value.Substring(0, 16) : value;
   else if (key == "tile" && int.TryParse(value, out int t)) g.Tile = t;
  }
  return true;
 }

 internal static bool HostOnSitePageForBar => HostOnSitePage;
 static bool HostOnSitePage => Find.WindowStack != null && Find.WindowStack.Windows.LastOrDefault(w => w is Page) is Page_SelectStartingSite;

 /// <summary>Host, with each lobby state: every player's selected tile on the starting site page.</summary>
 static string HostMarks() {
  foreach (var stale in guestSetup.Keys.Where(p => !guests.Contains(p)).ToList()) guestSetup.Remove(stale);
  if (!HostOnSitePage || Find.World == null) return "";
  var lines = new List<string>();
  var own = Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid;
  if (own.Valid) lines.Add(Clean(PlayerName) + "\t0\t" + own.tileId);
  foreach (var peer in guests)
   if (guestSetup.TryGetValue(peer, out var g) && g.Tile >= 0) lines.Add(Clean(NameOf(peer)) + "\t" + (guests.IndexOf(peer) + 1) + "\t" + g.Tile);
  string text = string.Join("\n", lines);
  return text.Length > 3900 ? text.Substring(0, 3900) : text;
 }

 static string Clean(string s) => (s ?? "").Replace('\t', ' ').Replace('\n', ' ');

 /// <summary>Host: guests whose copy of the planet is not ready (name, "generating" or "bad").</summary>
 internal static List<(string name, string world)> GuestWorlds() =>
  guests.Where(p => guestSetup.TryGetValue(p, out var g) && (g.World == "generating" || g.World == "bad")).Select(p => (NameOf(p), guestSetup[p].World)).ToList();

 internal static int GuestPlanetLines => Hosting && lobbyActive ? GuestWorlds().Count : 0;

 /// <summary>Host bar: one line per guest still generating the planet (or with a planet that came out differently).</summary>
 internal static float DrawGuestPlanets(Rect r) {
  float y = r.y;
  foreach (var (name, world) in GuestWorlds()) {
   Text.Font = GameFont.Tiny;
   GUI.color = world == "bad" ? CoopUi.Subtle : CoopUi.Warn;
   Widgets.Label(new Rect(r.x, y, r.width, 20f), CoopUi.T(world == "bad" ? "SetupGuestPlanetBad" : "SetupGuestPlanet", name).Truncate(r.width));
   GUI.color = Color.white; Text.Font = GameFont.Small;
   y += 20f;
  }
  return y;
 }

 /// <summary>Host, while the host bar draws: on the site page, a notice at the top while guests still generate the planet.</summary>
 internal static void DrawWaitForGuests() {
  if (!Hosting || !lobbyActive || !HostOnSitePage) return;
  int n = GuestWorlds().Count(g => g.world == "generating");
  if (n == 0) return;
  string text = CoopUi.T("SetupWaitGuestsPlanet", n);
  Text.Font = GameFont.Small;
  float w = Math.Min(UI.screenWidth - 40f, Text.CalcSize(text).x + 40f);
  var rect = new Rect((UI.screenWidth - w) / 2f, 60f, w, 40f);
  Find.WindowStack.ImmediateWindow(0x52435057, rect, WindowLayer.Super, () => {
   var r = rect.AtZero();
   Widgets.DrawBoxSolid(r, new Color(0.08f, 0.08f, 0.08f, 0.92f));
   GUI.color = CoopUi.Warn; Widgets.DrawBox(r);
   Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(r, text); Text.Anchor = TextAnchor.UpperLeft;
   GUI.color = Color.white;
  }, false, false, 0f);
 }

 // ---- guest ----

 static string lastStatus = "";
 static double statusAt;

 /// <summary>Guest, every frame: sends its status when it changed (and every 3 s, in case one got lost).</summary>
 internal static void SendLobbyStatus(string text) {
  if (!Connected || Lobby == null || client == null) return;
  double now = Time.realtimeSinceStartup;
  if (text == lastStatus && now - statusAt < 3) return;
  lastStatus = text; statusAt = now;
  client.Send(Kind.LobbyStatus, LobbyWire.Chat(text));
 }
}

/// <summary>The other players' selected tiles on the starting site page: a ring and a name at each tile.</summary>
internal static class SiteMarks {
 internal static void Draw() {
  if (Current.ProgramState != ProgramState.Entry || Find.World == null || Find.WorldCamera == null) return;
  var state = Session.Lobby;
  if (state == null || state.Marks.Length == 0) return;
  bool onSite = Session.Hosting ? Find.WindowStack.Windows.LastOrDefault(w => w is Page) is Page_SelectStartingSite : SetupMirror.OnSitePage;
  if (!onSite) return;
  var cam = Find.WorldCamera.transform.position;
  foreach (var line in state.Marks.Split('\n')) {
   var p = line.Split('\t');
   if (p.Length != 3 || !int.TryParse(p[1], out int color) || !int.TryParse(p[2], out int tileId)) continue;
   if (p[0] == Session.PlayerName || tileId < 0 || tileId >= Find.WorldGrid.TilesCount) continue;
   var pos = Find.WorldGrid.GetTileCenter(new PlanetTile(tileId));
   // Only tiles on the side of the planet the camera looks at.
   if (Vector3.Dot(pos.normalized, cam.normalized) < 0.2f) continue;
   Vector2 ui = GenWorldUI.WorldToUIPosition(pos);
   var c = Session.CursorColor((byte)color);
   GUI.color = c;
   var ring = new Rect(ui.x - 14f, ui.y - 14f, 28f, 28f);
   Widgets.DrawBox(ring, 3);
   GUI.DrawTexture(new Rect(ui.x - 3f, ui.y - 3f, 6f, 6f), BaseContent.WhiteTex);
   Text.Font = GameFont.Small;
   float w = Text.CalcSize(p[0]).x + 12f;
   var label = new Rect(ui.x + 16f, ui.y - 12f, w, 24f);
   GUI.color = new Color(0f, 0f, 0f, 0.6f); GUI.DrawTexture(label, BaseContent.WhiteTex);
   GUI.color = c; Widgets.Label(new Rect(label.x + 6f, label.y + 2f, w, 22f), p[0]);
   GUI.color = Color.white;
  }
 }
}

[HarmonyPatch(typeof(WorldInterface), nameof(WorldInterface.WorldInterfaceOnGUI))]
static class SiteMarksPatch {
 static void Postfix() { try { SiteMarks.Draw(); } catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not draw the players' tiles: " + e.Message, 0x5243534D); } }
}
}
