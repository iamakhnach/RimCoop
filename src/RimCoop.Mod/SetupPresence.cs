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

 /// <summary>Host bar: what a guest is doing in the lobby (planet being generated, ready…).</summary>
 static string GuestDoing(Peer p) {
  if (guestSetup.TryGetValue(p, out var g)) {
   if (g.World == "generating") return CoopUi.T("HostBar.GeneratingPlanet");
   if (g.World == "bad") return CoopUi.T("HostBar.PlanetDiffers");
  }
  return CoopUi.T("StateInLobby");
 }

 const float BarRow = 24f, BarChat = 200f;

 internal static float HostBarHeight() {
  float h = 30f + 4f;                              // title
  h += (1 + guests.Count(g => g.Connected)) * BarRow + 6f; // players
  if (guests.Count > 0) h += 28f;                 // share screen
  h += 118f;                                      // invitation card
  if (HostOnSitePage) h += 32f;                   // tile preview
  if (lobbyExpanded) h += BarChat;                // chat
  return h;
 }

 /// <summary>Host bar: one line of the invitation card — a small label, the value in a large font, a copy button.</summary>
 static void InviteRow(Rect r, string label, string value) {
  Text.Font = GameFont.Tiny; GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(r.x, r.y + 8f, 70f, 20f), label);
  Text.Font = GameFont.Medium; GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(r.x + 72f, r.y, r.width - 72f - 30f, 32f), value.Truncate(r.width - 102f));
  Text.Font = GameFont.Small; GUI.color = Color.white;
  CoopUi.CopyButton(new Rect(r.xMax - 24f, r.y + 5f, 22f, 22f), value);
 }

 /// <summary>Host bar: title and chat toggle, players with their colour and state, sharing the screen, the invitation (copy), the tile preview, the chat.</summary>
 internal static void DrawHostBar(Rect r) {
  float y = r.y;
  Text.Font = GameFont.Medium; GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(r.x, y, r.width - 110f, 30f), CoopUi.T("HostBar.Title"));
  GUI.color = Color.white; Text.Font = GameFont.Small;
  var chat = new Rect(r.xMax - 104f, y + 2f, 104f, 26f);
  int unread = Lobby?.Chat.Count ?? 0;
  if (Widgets.ButtonText(chat, CoopUi.T(lobbyExpanded ? "HostBar.HideChat" : "HostBar.ShowChat") + (unread > 0 && !lobbyExpanded ? " (" + unread + ")" : ""))) lobbyExpanded = !lobbyExpanded;
  y += 34f;
  // Players.
  var rows = new List<(string name, string doing, Color color, Color stateColor)> { (PlayerName + " " + CoopUi.T("You"), CoopUi.T("RoleHost"), CursorColor(0), CoopUi.Subtle) };
  foreach (var p in guests.Where(g => g.Connected)) {
   string doing = GuestDoing(p);
   bool busy = guestSetup.TryGetValue(p, out var g) && g.World == "generating";
   rows.Add((NameOf(p), doing, CursorColor((byte)(guests.IndexOf(p) + 1)), busy ? CoopUi.Warn : CoopUi.Good));
  }
  for (int i = 0; i < rows.Count; i++) {
   var row = new Rect(r.x, y, r.width, BarRow - 2f);
   if (i % 2 == 1) Widgets.DrawLightHighlight(row);
   GUI.color = rows[i].color; GUI.DrawTexture(new Rect(row.x + 4f, row.y + 7f, 9f, 9f), BaseContent.WhiteTex);
   GUI.color = Color.white; Widgets.Label(new Rect(row.x + 20f, row.y + 1f, row.width * 0.5f, 22f), rows[i].name.Truncate(row.width * 0.5f - 20f));
   GUI.color = rows[i].stateColor; Text.Anchor = TextAnchor.UpperRight; Text.Font = GameFont.Tiny;
   Widgets.Label(new Rect(row.x + row.width * 0.45f, row.y + 3f, row.width * 0.55f - 4f, 20f), rows[i].doing.Truncate(row.width * 0.55f - 4f));
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   y += BarRow;
  }
  y += 6f;
  if (guests.Count > 0) {
   var share = new Rect(r.x, y, r.width, 24f);
   Widgets.CheckboxLabeled(share, CoopUi.T("HostBar.ShareScreen"), ref ShareSetupScreen);
   TooltipHandler.TipRegion(share, CoopUi.T("ScreenShareTip"));
   y += 28f;
  }
  // The invitation card: the address with its port and the room code, large, each with a copy button,
  // and the whole invitation text to paste into a messenger.
  string ip = LocalAddresses().FirstOrDefault() ?? "?";
  string address = ip + ":" + lobbyPort;
  var card = new Rect(r.x, y, r.width, 112f);
  Widgets.DrawBoxSolid(card, new Color(0f, 0f, 0f, 0.28f));
  GUI.color = new Color(1f, 1f, 1f, 0.12f); Widgets.DrawBox(card); GUI.color = Color.white;
  var c = card.ContractedBy(8f);
  InviteRow(new Rect(c.x, c.y, c.width, 30f), CoopUi.T("Address"), address);
  InviteRow(new Rect(c.x, c.y + 34f, c.width, 30f), CoopUi.T("RoomCode"), lobbyCode);
  var all = new Rect(c.x, c.y + 70f, c.width, 26f);
  if (Widgets.ButtonText(all, CoopUi.T("CopyInvite"))) {
   string invite = CoopUi.T("InviteText", ip, lobbyPort + " · " + lobbyCode);
   GUIUtility.systemCopyBuffer = invite;
   Messages.Message(CoopUi.T("Copied", invite), MessageTypeDefOf.SilentInput, false);
  }
  y += 118f;
  if (HostOnSitePage) {
   var tile = Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid;
   if (Widgets.ButtonText(new Rect(r.x, y, r.width, 28f), CoopUi.T("SetupTilePreview"), active: tile.Valid) && tile.Valid) MapReroll.OpenPreview(tile);
   y += 32f;
  }
  if (!lobbyExpanded) return;
  var s = Lobby;
  var area = new Rect(r.x, y, r.width, BarChat - 4f);
  Widgets.DrawMenuSection(area);
  var inner = area.ContractedBy(6f);
  var lines = s?.Chat.Skip(Math.Max(0, s.Chat.Count - 4)).ToArray() ?? new LobbyLine[0];
  float cy = inner.y;
  if (lines.Length == 0) { GUI.color = CoopUi.Subtle; Widgets.Label(new Rect(inner.x, cy, inner.width, 40f), CoopUi.T("ChatEmpty")); GUI.color = Color.white; }
  foreach (var line in lines) {
   GUI.color = CoopUi.Accent; Widgets.Label(new Rect(inner.x, cy, inner.width, 20f), line.Author); GUI.color = Color.white;
   float h = Math.Min(36f, Text.CalcHeight(line.Text, inner.width));
   Widgets.Label(new Rect(inner.x, cy + 18f, inner.width, h), line.Text);
   cy += h + 22f;
   if (cy > inner.yMax - 40f) break;
  }
  lobbyInput = Widgets.TextField(new Rect(inner.x, inner.yMax - 28f, inner.width - 80f, 28f), lobbyInput);
  if (Widgets.ButtonText(new Rect(inner.xMax - 74f, inner.yMax - 28f, 74f, 28f), CoopUi.T("Send"))) { SendLobbyChat(lobbyInput); lobbyInput = ""; }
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
