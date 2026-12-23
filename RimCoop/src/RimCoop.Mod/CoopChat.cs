using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;
using RimWorld.Planet;

namespace RimCoop {
/// <summary>
/// In-game chat and map pings. Both travel as Dialog commands, so every player gets them in the same
/// order; applying one changes no game state (a message on screen, a marker drawn by this player's UI).
/// Enter opens the chat line; Alt + left click marks a place on the map for everyone.
/// </summary>
internal static class CoopChat {
 internal const int MaxLength = 200;
 internal sealed class Line { public string Author = "", Text = "", Clock = ""; public float At; public bool Mine; }
 sealed class Ping { public int Map; public IntVec3 Cell; public string Author = ""; public float At; }

 static readonly List<Line> lines = new List<Line>();
 static readonly List<Ping> pings = new List<Ping>();
 const float LineSeconds = 20f, PingSeconds = 8f;

 internal static string LastPing => pings.Count == 0 ? "-" : pings[pings.Count - 1].Author + "@" + pings[pings.Count - 1].Cell;
 internal static IReadOnlyList<(string author, string text)> History => lines.Select(l => (l.Author, l.Text)).ToList();
 internal static IReadOnlyList<Line> Lines => lines;
 /// <summary>Grows with every message, so an open chat window can tell that something new arrived.</summary>
 internal static int Received { get; private set; }
 /// <summary>What this player sent, newest last (Up in the chat line brings them back).</summary>
 internal static readonly List<string> Sent = new List<string>();

 internal static string Clean(string text) {
  text = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
  // Rich text tags would let one player restyle every message.
  text = text.Replace('<', '‹').Replace('>', '›');
  return text.Length > MaxLength ? text.Substring(0, MaxLength) : text;
 }

 internal static void Send(string text) {
  text = Clean(text);
  if (text.Length == 0) return;
  Sent.Remove(text); Sent.Add(text); while (Sent.Count > 20) Sent.RemoveAt(0);
  DialogSync.SubmitChat(text);
 }

 internal static void SendPing(Map map, IntVec3 cell) {
  if (map == null || !cell.InBounds(map)) return;
  DialogSync.SubmitPing(map, cell);
 }

 static string Author(Intent c) => string.IsNullOrEmpty(c.Def) ? "RimCoop.ChatSomeone".Translate().ToString() : Clean(c.Def);

 internal static string? ApplyChat(Intent c) {
  string text = Clean(c.Option ?? "");
  if (text.Length == 0) return null;
  string author = Author(c);
  bool mine = Session.IsLocalScope(c.Scope);
  if (SquadRules.TeamChat(text, out string body)) {
   var squads = SquadState.Current;
   int team = squads?.OfPlayer(c.Def) ?? 0;
   if (team > 0) {
    if (!mine && squads!.OfPlayer(Squads.LocalName) != team) return null;
    text = CoopUi.T("Squad.ChatMark", body);
   } else text = body;
   if (body.Length == 0) return null;
  }
  lines.Add(new Line { Author = author, Text = text, At = Time.realtimeSinceStartup, Mine = mine, Clock = DateTime.Now.ToString("HH:mm") });
  while (lines.Count > 300) lines.RemoveAt(0);
  Received++;
  // What players write stays out of the game's log: logs are handed to other people.
  Log.Message("[RimCoop] Chat line from " + author + ".");
  if (!mine) SoundDefOf.Tick_High.PlayOneShotOnCamera();
  return null;
 }

 internal static string? ApplyPing(Intent c) {
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  if (map == null) return null;
  var cell = new IntVec3(c.X, 0, c.Z);
  if (!cell.InBounds(map)) return null;
  string author = Author(c);
  pings.RemoveAll(p => p.Author == author);
  pings.Add(new Ping { Map = map.uniqueID, Cell = cell, Author = author, At = Time.realtimeSinceStartup });
  // A message (not a letter, not archived): clicking it jumps to the place.
  Messages.Message("RimCoop.PingMessage".Translate(author), new LookTargets(cell, map), MessageTypeDefOf.NeutralEvent, historical: false);
  return null;
 }

 /// <summary>The pings still showing on a map, with their age in seconds (for the minimap).</summary>
 internal static IEnumerable<(IntVec3 cell, string author, float age)> PingsOn(Map map) {
  float now = Time.realtimeSinceStartup;
  foreach (var p in pings) if (p.Map == map.uniqueID && now - p.At <= PingSeconds) yield return (p.Cell, p.Author, now - p.At);
 }

 internal static void Clear() { lines.Clear(); pings.Clear(); Sent.Clear(); PanelOpen = false; readMark = 0; input = ""; seen = ""; follow = true; }
#if RIMCOOP_QA
 /// <summary>UI tour: a message in the history without the network.</summary>
 internal static void QaAddLine(string author, string text, bool mine, string clock) { lines.Add(new Line { Author = author, Text = text, Mine = mine, Clock = clock, At = Time.realtimeSinceStartup }); Received++; }
#endif

 internal static string Format(Line l) =>
  l.Author.Colorize(ChatUi.ColorOf(l.Author, l.Mine)) + "  " + l.Text;

 // ---- drawing ----

 internal static void DrawPingsWorld() {
  var map = Find.CurrentMap;
  if (map == null || pings.Count == 0) return;
  float now = Time.realtimeSinceStartup;
  pings.RemoveAll(p => now - p.At > PingSeconds);
  foreach (var p in pings) {
   if (p.Map != map.uniqueID) continue;
   float age = now - p.At;
   float pulse = 1.2f + 1.8f * ((age * 1.5f) % 1f);
   var center = p.Cell.ToVector3Shifted();
   GenDraw.DrawCircleOutline(center, pulse, SimpleColor.Yellow);
   GenDraw.DrawCircleOutline(center, 0.7f, SimpleColor.Yellow);
  }
 }

// The ring drawn in the world shrinks to a dot when the camera is far away and is gone when the ping is off screen,
 // so the marker is also drawn in screen space: a pulsing frame of constant size, and at the edge of the screen an
 // arrow-like tab with the author's name and the distance while the ping is out of view.
 static void DrawPingMarker(Ping p, float now) {
  var cell = p.Cell;
  Vector2 at = cell.ToVector3Shifted().MapToUIPosition();
  const float margin = 36f;
  var view = new Rect(margin, margin, UI.screenWidth - 2f * margin, UI.screenHeight - 150f - margin);
  var yellow = Color.yellow;
  Text.Font = GameFont.Tiny;
  if (view.Contains(at)) {
   float pulse = (now - p.At) * 1.5f % 1f;
   float size = 22f + 38f * pulse;
   GUI.color = new Color(yellow.r, yellow.g, yellow.b, 1f - pulse * 0.7f);
   Widgets.DrawBox(new Rect(at.x - size / 2f, at.y - size / 2f, size, size), 2);
   GUI.color = yellow;
   GUI.DrawTexture(new Rect(at.x - 4f, at.y - 4f, 8f, 8f), BaseContent.WhiteTex);
   GUI.color = Color.white;
   GenMapUI.DrawThingLabel(at + new Vector2(0f, -22f), p.Author, yellow);
   return;
  }
  var center = view.center;
  Vector2 dir = at - center;
  if (dir.sqrMagnitude < 1f) dir = Vector2.up;
  float k = Mathf.Min(view.width / 2f / Mathf.Max(0.001f, Mathf.Abs(dir.x)), view.height / 2f / Mathf.Max(0.001f, Mathf.Abs(dir.y)));
  Vector2 edge = center + dir * k;
  int cells = (int)Find.CameraDriver.MapPosition.DistanceTo(cell);
  string text = p.Author + " · " + cells;
  Vector2 size2 = Text.CalcSize(text);
  var tab = new Rect(Mathf.Clamp(edge.x - size2.x / 2f - 6f, 4f, UI.screenWidth - size2.x - 16f), Mathf.Clamp(edge.y - 11f, 4f, UI.screenHeight - 150f), size2.x + 12f, 22f);
  GUI.color = new Color(0f, 0f, 0f, 0.7f);
  GUI.DrawTexture(tab, BaseContent.WhiteTex);
  GUI.color = yellow;
  Widgets.DrawBox(tab, 2);
  Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(tab, text);
  Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
  if (Widgets.ButtonInvisible(tab)) CameraJumper.TryJump(new GlobalTargetInfo(cell, Find.CurrentMap));
  TooltipHandler.TipRegion(tab, "RimCoop.JumpToPlayer".Translate(p.Author));
  Text.Font = GameFont.Small;
 }

 internal static void DrawOverlay() {
  float now = Time.realtimeSinceStartup;
  var map = Find.CurrentMap;
  if (map != null) {
   foreach (var p in pings) {
    if (p.Map != map.uniqueID) continue;
    DrawPingMarker(p, now);
   }
  }
  DrawPanel();
  var recent = lines.Skip(Math.Max(0, lines.Count - 6)).Where(l => now - l.At < LineSeconds).ToList();
  if (PanelOpen) return;
  if (recent.Count == 0) return;
  Text.Font = GameFont.Small;
  const float width = PanelW;
  var heights = recent.Select(l => Text.CalcHeight(Format(l), width - 22f) + 8f).ToList();
  var home = Home(width, heights.Sum() + 3f * recent.Count);
  float y = home.y;
  for (int i = 0; i < recent.Count; i++) {
   var l = recent[i];
   float alpha = Mathf.Clamp01((LineSeconds - (now - l.At)) / 3f);
   float wide = Mathf.Min(width, Text.CalcSize(l.Author + "  " + l.Text).x + 28f);
   // Toward the minimap: the lines hug it, whichever side of it they stand on.
   var rect = new Rect(home.x < MiniMap.ChatAnchor.x ? home.xMax - wide : home.x, y, wide, heights[i]);
   if (MiniMap.Tactical) { var back = ModTheme.Back; GUI.color = Color.white; ModTheme.Rounded(rect, new Color(back.r, back.g, back.b, 0.9f * alpha), 6f); }
   else { GUI.color = new Color(0.06f, 0.07f, 0.08f, 0.78f * alpha); GUI.DrawTexture(rect, BaseContent.WhiteTex); }
   var color = ChatUi.ColorOf(l.Author, l.Mine);
   GUI.color = new Color(color.r, color.g, color.b, alpha);
   GUI.DrawTexture(new Rect(rect.x, rect.y, 3f, rect.height), BaseContent.WhiteTex);
   GUI.color = new Color(1f, 1f, 1f, alpha);
   Widgets.Label(new Rect(rect.x + 13f, rect.y + 4f, width - 22f, rect.height), Format(l));
   y += heights[i] + 3f;
  }
  GUI.color = Color.white;
 }

 // ---- the panel under the map ----

 const float PanelW = 400f, PanelH = 300f, BottomEdge = 40f;
 /// <summary>Hidden by default; the button under the minimap (or Enter) shows it.</summary>
 internal static bool PanelOpen { get; private set; }
 static bool focusNext, follow = true;
 static string input = "", seen = "";
 static Vector2 scroll;
 static int recall = -1, readMark;
 static readonly List<ChatUi.Message> shown = new List<ChatUi.Message>();
 const string InputName = "RimCoopChatInput";

 internal static void OpenPanel() { PanelOpen = true; focusNext = true; }
 internal static void ClosePanel() { PanelOpen = false; focusNext = false; recall = -1; if (GUI.GetNameOfFocusedControl() == InputName) UI.UnfocusCurrentControl(); }

 /// <summary>Beside the minimap, level with its top: to its left, or to its right when there is no room.</summary>
 static Rect Home(float width, float height) {
  var map = MiniMap.ChatAnchor;
  float x = map.x - 8f - width;
  if (x < 8f) x = Mathf.Min(map.xMax + 8f, UI.screenWidth - width - 8f);
  return new Rect(x, Mathf.Clamp(map.y, 8f, Mathf.Max(8f, UI.screenHeight - BottomEdge - height)), width, height);
 }

 /// <summary>The button's place: under the minimap, or beside its foot when the map stands at the bottom of the screen.</summary>
 static Rect ButtonPlace() {
  var map = MiniMap.ChatAnchor;
  float width = Mathf.Max(120f, map.width);
  if (map.yMax + 32f <= UI.screenHeight - BottomEdge) return new Rect(map.xMax - width, map.yMax + 4f, width, 28f);
  float x = map.x - 128f >= 8f ? map.x - 128f : map.xMax + 8f;
  return new Rect(x, UI.screenHeight - BottomEdge - 28f, 120f, 28f);
 }

 static void DrawPanel() {
  var font = Text.Font; var anchor = Text.Anchor;
  Text.Font = GameFont.Small; Text.Anchor = TextAnchor.UpperLeft;
  var ev = Event.current;
  if (!PanelOpen) {
   int unread = Received - readMark;
   if (MiniMap.ChatButton(ButtonPlace(), CoopUi.T("Chat") + (unread > 0 ? " (" + unread + ")" : ""), unread > 0)) OpenPanel();
   Text.Font = font; Text.Anchor = anchor;
   return;
  }
  readMark = Received;
  var r = Home(PanelW, PanelH);
  bool firm = MiniMap.Tactical;
  if (firm) {
   ModTheme.Rounded(r.ExpandedBy(1f), ModTheme.Hover, 11f);
   ModTheme.Rounded(r, ModTheme.Back, 10f);
  } else {
   Widgets.DrawBoxSolid(r, Widgets.WindowBGFillColor);
   GUI.color = new Color(1f, 1f, 1f, 0.25f); Widgets.DrawBox(r); GUI.color = Color.white;
  }
  var inner = r.ContractedBy(8f);
  GUI.color = firm ? ModTheme.Text : CoopUi.Accent;
  Widgets.Label(new Rect(inner.x + (firm ? 4f : 0f), inner.y + 2f, inner.width - 100f, 24f), CoopUi.T("Chat"));
  GUI.color = Color.white;
  var hide = new Rect(inner.xMax - 90f, inner.y, 90f, 26f);
  if (firm ? MiniMap.ThemeButton(hide, CoopUi.T("ChatHide"), false) : ModTheme.ClassicButton(hide, CoopUi.T("ChatHide"), false)) { ClosePanel(); Text.Font = font; Text.Anchor = anchor; return; }
  var inputRow = new Rect(inner.x, inner.yMax - 30f, inner.width, 30f);
  var list = new Rect(inner.x, inner.y + 30f, inner.width, inputRow.y - inner.y - 36f);
  shown.Clear();
  foreach (var l in lines) shown.Add(new ChatUi.Message { Author = l.Author, Text = l.Text, Clock = l.Clock, Mine = l.Mine });
  ChatUi.Firm = firm;
  try { ChatUi.History(list, shown, ref scroll, ref follow, ref seen, Received.ToString()); }
  finally { ChatUi.Firm = false; }

  bool focused = GUI.GetNameOfFocusedControl() == InputName;
  bool key = ev.type == EventType.KeyDown;
  bool send = key && focused && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter);
  if (key && focused && ev.keyCode == KeyCode.Escape) { ev.Use(); ClosePanel(); Text.Font = font; Text.Anchor = anchor; return; }
  if (key && focused && (ev.keyCode == KeyCode.UpArrow || ev.keyCode == KeyCode.DownArrow) && Sent.Count > 0) {
   if (recall < 0) recall = Sent.Count;
   recall = Mathf.Clamp(recall + (ev.keyCode == KeyCode.UpArrow ? -1 : 1), 0, Sent.Count);
   input = recall < Sent.Count ? Sent[recall] : "";
   ev.Use();
  }
  if (send) ev.Use();
  GUI.SetNextControlName(InputName);
  var field = new Rect(inputRow.x, inputRow.y, inputRow.width - 98f, inputRow.height);
  string typed;
  if (firm) {
   ModTheme.Rounded(field, ModTheme.Head, 5f);
   var style = new GUIStyle(Text.CurTextFieldStyle);
   foreach (var state in new[] { style.normal, style.hover, style.focused, style.active }) { state.background = null; state.textColor = ModTheme.Text; }
   typed = GUI.TextField(field, input, MaxLength, style);
  } else typed = Widgets.TextField(field, input, MaxLength);
  if (typed != input) { input = typed; recall = -1; }
  if (focusNext) { GUI.FocusControl(InputName); focusNext = false; }
  var sendAt = new Rect(inputRow.xMax - 92f, inputRow.y, 92f, inputRow.height);
  bool ready = input.Trim().Length > 0;
  if ((firm ? MiniMap.ThemeButton(sendAt, "RimCoop.ChatSend".Translate(), ready) : CoopUi.PrimaryButton(sendAt, "RimCoop.ChatSend".Translate(), ready)) || send) {
   if (input.Trim().Length > 0) { Send(input); input = ""; recall = -1; follow = true; focusNext = true; }
  }
  // The panel is not a window: keep its clicks away from the map under it.
  if (ev.type == EventType.MouseDown && r.Contains(ev.mousePosition)) ev.Use();
  Text.Font = font; Text.Anchor = anchor;
 }

 internal static bool Active => Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing;
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class CoopChatWorldDrawPatch {
 static void Postfix() { if (CoopChat.Active) CoopChat.DrawPingsWorld(); }
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceOnGUI_AfterMainTabs))]
static class CoopChatOverlayPatch {
 static void Postfix() { if (CoopChat.Active) CoopChat.DrawOverlay(); }
}

/// <summary>Alt + left click on the map: a ping for everyone (runs after windows took their clicks).</summary>
[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.HandleMapClicks))]
static class CoopPingClickPatch {
 static void Prefix() {
  var ev = Event.current;
  if (ev == null || ev.type != EventType.MouseDown || ev.button != 0 || !ev.alt || !CoopChat.Active) return;
  var map = Find.CurrentMap;
  if (map == null || WorldRendererUtility.WorldSelected) return;
  var cell = UI.MouseCell();
  if (!cell.InBounds(map)) return;
  CoopChat.SendPing(map, cell);
  ev.Use();
 }
}

/// <summary>Enter on the map (when nothing else took the key) shows the chat panel and focuses its line.</summary>
[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.HandleLowPriorityInput))]
static class CoopChatKeyPatch {
 static void Prefix() {
  var ev = Event.current;
  if (ev == null || ev.type != EventType.KeyDown || (ev.keyCode != KeyCode.Return && ev.keyCode != KeyCode.KeypadEnter) || !CoopChat.Active) return;
  if (Find.WindowStack.WindowsForcePause || GUIUtility.keyboardControl != 0) return;
  CoopChat.OpenPanel();
  ev.Use();
 }
}
}
