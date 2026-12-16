using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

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
 internal static void ForgetGuestSetups() => guestSetup.Clear();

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

 const float BarHead = 52f, BarRow = 38f, BarWaiting = 40f, BarInvite = 154f, BarChat = 244f;
 static readonly LobbyChatView hostBarChat = new LobbyChatView("RimCoopHostBarChat");
 static readonly Color BarWell = new Color(0f, 0f, 0f, 0.28f);
 static LobbyLine? barChatRead;
 static double inviteCopiedAt = -100;

 internal static float HostBarHeight() {
  int connected = guests.Count(g => g.Connected);
  float h = BarHead + (1 + connected) * BarRow;
  if (connected == 0) h += BarWaiting;
  h += 4f + BarInvite;
  if (HostOnSitePage) h += 38f;
  if (lobbyExpanded) h += BarChat;
  return h;
 }

 /// <summary>Host bar: the title, how many are in the lobby, and the chat toggle with the number of unread lines.</summary>
 static void BarHeader(Rect r) {
  var button = new Rect(r.xMax - 96f, r.y + 5f, 96f, 28f);
  Text.Font = GameFont.Medium; GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(r.x, r.y, r.width - 104f, 30f), CoopUi.T("HostBar.Title"));
  Text.Font = GameFont.Tiny; GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(r.x, r.y + 28f, r.width - 104f, 18f), CoopUi.T("Players", 1 + guests.Count(g => g.Connected)));
  Text.Font = GameFont.Small; GUI.color = Color.white;
  if (CoopUi.SecondaryButton(button, CoopUi.T(lobbyExpanded ? "HostBar.HideChat" : "HostBar.ShowChat"))) lobbyExpanded = !lobbyExpanded;

  var chat = Lobby?.Chat;
  int count = chat?.Count ?? 0;
  if (lobbyExpanded) barChatRead = count > 0 ? chat![count - 1] : null;
  int unread = count - 1 - (barChatRead == null || chat == null ? -1 : chat.LastIndexOf(barChatRead));
  if (!lobbyExpanded && unread > 0) {
   var badge = new Rect(button.x - 8f, button.y - 5f, 20f, 18f);
   Widgets.DrawBoxSolid(badge, CoopUi.Warn);
   Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = Color.black;
   Widgets.Label(badge, unread.ToString());
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  }
  Widgets.DrawBoxSolid(new Rect(r.x, r.y + BarHead - 5f, r.width, 1f), new Color(1f, 1f, 1f, 0.11f));
  Widgets.DrawBoxSolid(new Rect(r.x, r.y + BarHead - 6f, 56f, 3f), CoopUi.Accent);
 }

 /// <summary>Host bar: a player card — the initial on the player's colour, the name, and a tag with the role or state.</summary>
 static void BarPlayer(Rect r, string name, bool you, Color color, string tag, Color tagColor) {
  CoopUi.Panel(r);
  var avatar = new Rect(r.x + 4f, r.y + 4f, r.height - 8f, r.height - 8f);
  Widgets.DrawBoxSolid(avatar, color);
  Text.Anchor = TextAnchor.MiddleCenter; GUI.color = new Color(0.08f, 0.08f, 0.08f);
  Widgets.Label(avatar, name.Length > 0 ? name.Substring(0, 1).ToUpper() : "?");

  Text.Font = GameFont.Tiny;
  float tagWidth = Math.Min(Text.CalcSize(tag).x + 14f, r.width * 0.52f);
  var pill = new Rect(r.xMax - tagWidth - 6f, r.y + 7f, tagWidth, r.height - 14f);
  Widgets.DrawBoxSolid(pill, new Color(tagColor.r, tagColor.g, tagColor.b, 0.16f));
  GUI.color = tagColor;
  Widgets.Label(pill, tag.Truncate(tagWidth - 8f));
  TooltipHandler.TipRegion(pill, tag);

  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.MiddleLeft; GUI.color = Color.white;
  float x = avatar.xMax + 8f, room = pill.x - x - 6f;
  string suffix = you ? " " + CoopUi.T("You") : "";
  float suffixWidth = you ? Text.CalcSize(suffix).x : 0f;
  string shown = name.Truncate(room - suffixWidth);
  Widgets.Label(new Rect(x, r.y, room - suffixWidth, r.height), shown);
  if (you) {
   GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(x + Math.Min(Text.CalcSize(shown).x, room - suffixWidth), r.y, suffixWidth + 2f, r.height), suffix);
  }
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
 }

 /// <summary>Host bar: a clickable field of the invitation — label, value and the copy icon; a click anywhere copies.</summary>
 static void InviteField(Rect r, string label, string value, string shown, bool large) {
  bool over = Mouse.IsOver(r);
  Widgets.DrawBoxSolid(r, BarWell);
  if (over) Widgets.DrawBoxSolid(r, new Color(1f, 1f, 1f, 0.06f));
  Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleLeft; GUI.color = CoopUi.Subtle;
  Widgets.Label(new Rect(r.x + 10f, r.y, 90f, r.height), label);
  // The whole address with its port: a smaller font rather than a cut-off port.
  float room = r.width - 100f - 34f;
  Text.Font = large ? GameFont.Medium : GameFont.Small;
  if (Text.CalcSize(shown).x > room) Text.Font = GameFont.Small;
  Text.Anchor = TextAnchor.MiddleRight; GUI.color = large ? CoopUi.Accent : Color.white;
  Widgets.Label(new Rect(r.x + 100f, r.y, room, r.height), shown.Truncate(room));
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = over ? Color.white : CoopUi.Subtle;
  GUI.DrawTexture(new Rect(r.xMax - 26f, r.center.y - 9f, 18f, 18f), TexButton.Copy);
  GUI.color = Color.white;
  TooltipHandler.TipRegion(r, CoopUi.T("CopyTip"));
  MouseoverSounds.DoRegion(r);
  if (Widgets.ButtonInvisible(r)) CopyFromBar(value);
 }

 static void CopyFromBar(string text) {
  CoopUi.Click();
  GUIUtility.systemCopyBuffer = text;
  Rand.PushState();
  try { Messages.Message(CoopUi.T("Copied", text.Replace('\n', ' ')), MessageTypeDefOf.SilentInput, false); } finally { Rand.PopState(); }
 }

 /// <summary>Host bar: title and chat toggle, player cards with their colour and state, the invitation (copy), the tile preview, the chat.</summary>
 internal static void DrawHostBar(Rect r) {
  BarHeader(r);
  float y = r.y + BarHead;
  BarPlayer(new Rect(r.x, y, r.width, BarRow - 4f), PlayerName, true, CursorColor(0), CoopUi.T("RoleHost"), CoopUi.Accent);
  y += BarRow;
  bool alone = true;
  foreach (var p in guests.Where(g => g.Connected)) {
   bool busy = guestSetup.TryGetValue(p, out var g) && (g.World == "generating" || g.World == "bad");
   BarPlayer(new Rect(r.x, y, r.width, BarRow - 4f), NameOf(p), false, CursorColor((byte)(guests.IndexOf(p) + 1)), GuestDoing(p), busy ? CoopUi.Warn : CoopUi.Good);
   y += BarRow;
   alone = false;
  }
  if (alone) {
   Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = CoopUi.Subtle;
   Widgets.Label(new Rect(r.x, y, r.width, BarWaiting - 4f), CoopUi.T("WaitingForFriends"));
   Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   y += BarWaiting;
  }
  y += 4f;

  // The invitation card: the room code (large) and the address with its port, each copied by a click,
  // and the whole invitation text to paste into a messenger.
  string ip = LocalAddresses().FirstOrDefault() ?? "?";
  var card = new Rect(r.x, y, r.width, BarInvite - 6f);
  CoopUi.Panel(card);
  var c = card.ContractedBy(8f);
  string code = lobbyCode.Length == 6 ? lobbyCode.Substring(0, 3) + " " + lobbyCode.Substring(3) : lobbyCode;
  InviteField(new Rect(c.x, c.y, c.width, 50f), CoopUi.T("RoomCode"), lobbyCode, code, true);
  InviteField(new Rect(c.x, c.y + 54f, c.width, 34f), CoopUi.T("Address"), ip + ":" + lobbyPort, ip + ":" + lobbyPort, false);
  bool copied = Time.realtimeSinceStartup - inviteCopiedAt < 2;
  if (CoopUi.PrimaryButton(new Rect(c.x, c.yMax - 34f, c.width, 34f), CoopUi.T(copied ? "HostBar.Copied" : "CopyInvite"))) {
   CopyFromBar(CoopUi.T("InviteText", ip, lobbyPort + " · " + lobbyCode));
   inviteCopiedAt = Time.realtimeSinceStartup;
  }
  y += BarInvite;

  if (HostOnSitePage) {
   var tile = Find.WorldInterface?.SelectedTile ?? PlanetTile.Invalid;
   if (CoopUi.SecondaryButton(new Rect(r.x, y, r.width, 32f), CoopUi.T("SetupTilePreview"), tile.Valid)) MapReroll.OpenPreview(tile);
   y += 38f;
  }
  if (!lobbyExpanded) return;
  var s = Lobby;
  var area = new Rect(r.x, y, r.width, BarChat - 4f);
  CoopUi.Panel(area);
  var inner = area.ContractedBy(6f);
  hostBarChat.Draw(new Rect(inner.x, inner.y, inner.width, inner.height - 34f), new Rect(inner.x, inner.yMax - 28f, inner.width, 28f), (IList<LobbyLine>?)s?.Chat ?? new List<LobbyLine>(), ref lobbyInput);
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
   Widgets.DrawBoxSolid(r, new Color(0.08f, 0.09f, 0.1f, 0.95f));
   Widgets.DrawBoxSolid(new Rect(r.x, r.y, 4f, r.height), CoopUi.Warn);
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
