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
  lines.Add(new Line { Author = author, Text = text, At = Time.realtimeSinceStartup, Mine = mine, Clock = DateTime.Now.ToString("HH:mm") });
  while (lines.Count > 300) lines.RemoveAt(0);
  Received++;
  Log.Message("[RimCoop] Chat " + author + ": " + text);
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

 internal static void Clear() { lines.Clear(); pings.Clear(); }
#if RIMCOOP_QA
 /// <summary>UI tour: a message in the history without the network.</summary>
 internal static void QaAddLine(string author, string text, bool mine, string clock) { lines.Add(new Line { Author = author, Text = text, Mine = mine, Clock = clock, At = Time.realtimeSinceStartup }); Received++; }
#endif

 internal static string Format(Line l) =>
  l.Clock.Colorize(ColoredText.SubtleGrayColor) + " " + l.Author.Colorize(l.Mine ? ColoredText.FactionColor_Ally : ColoredText.NameColor) + ": " + l.Text;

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
  var recent = lines.Skip(Math.Max(0, lines.Count - 6)).Where(l => now - l.At < LineSeconds).ToList();
  if (recent.Count == 0 || Find.WindowStack.IsOpen<Dialog_CoopChat>()) return;
  Text.Font = GameFont.Small;
  const float width = 520f;
  var heights = recent.Select(l => Text.CalcHeight(Format(l), width - 12f) + 4f).ToList();
  float y = UI.screenHeight - 120f - heights.Sum();
  for (int i = 0; i < recent.Count; i++) {
   var l = recent[i];
   float alpha = Mathf.Clamp01((LineSeconds - (now - l.At)) / 3f);
   var rect = new Rect(12f, y, width, heights[i]);
   GUI.color = new Color(0f, 0f, 0f, 0.45f * alpha);
   GUI.DrawTexture(rect, BaseContent.WhiteTex);
   GUI.color = new Color(1f, 1f, 1f, alpha);
   Widgets.Label(new Rect(rect.x + 6f, rect.y + 2f, rect.width - 12f, rect.height), Format(l));
   y += heights[i];
  }
  GUI.color = Color.white;
 }

 internal static bool Active => Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing;
}

/// <summary>
/// The chat window: the history scrolls freely (mouse wheel or the bar); it follows new messages only while it
/// is scrolled to the bottom, otherwise a "new messages" button takes it there. Long messages wrap. Enter
/// sends, Escape closes, Up and Down bring back what this player sent before. The window can be resized.
/// </summary>
internal sealed class Dialog_CoopChat : Window {
 string text = "";
 bool focused, follow = true;
 Vector2 scroll;
 int seen, recall = -1;
 public override Vector2 InitialSize => new Vector2(560f, 340f);
 public Dialog_CoopChat() { closeOnClickedOutside = true; doCloseX = true; absorbInputAroundWindow = false; preventCameraMotion = false; forcePause = false; draggable = true; resizeable = true; }
 protected override void SetInitialSizeAndPosition() { windowRect = new Rect(12f, UI.screenHeight - InitialSize.y - 80f, InitialSize.x, InitialSize.y); }

 public override void DoWindowContents(Rect inRect) {
  Text.Font = GameFont.Small;
  var lines = CoopChat.Lines;
  var hint = new Rect(inRect.x, inRect.yMax - 18f, inRect.width, 18f);
  var input = new Rect(inRect.x, hint.y - 34f, inRect.width - 110f, 32f);
  var list = new Rect(inRect.x, inRect.y, inRect.width, input.y - inRect.y - 6f);
  float width = list.width - 20f;
  var heights = new float[lines.Count];
  float total = 0f;
  for (int i = 0; i < lines.Count; i++) { heights[i] = Text.CalcHeight(CoopChat.Format(lines[i]), width) + 2f; total += heights[i]; }
  float height = Math.Max(list.height, total);
  float bottom = Math.Max(0f, height - list.height);
  // Pinned to the newest message while following (new messages, a resized window); the wheel or the bar
  // moves it up and that ends following until the player scrolls back down.
  if (follow) { scroll.y = bottom; seen = CoopChat.Received; }
  Widgets.BeginScrollView(list, ref scroll, new Rect(0f, 0f, width, height));
  if (lines.Count == 0) { GUI.color = CoopUi.Subtle; Widgets.Label(new Rect(0f, 0f, width, 30f), "RimCoop.ChatEmpty".Translate()); GUI.color = Color.white; }
  float y = height - total;
  for (int i = 0; i < lines.Count; i++) {
   var row = new Rect(0f, y, width, heights[i]);
   // Only the rows in view are drawn: the history keeps up to 300 messages.
   if (row.yMax >= scroll.y && row.y <= scroll.y + list.height) {
    if (lines[i].Mine) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.04f));
    Widgets.Label(row, CoopChat.Format(lines[i]));
   }
   y += heights[i];
  }
  Widgets.EndScrollView();
  follow = scroll.y >= bottom - 4f;
  if (follow) seen = CoopChat.Received;
  else if (CoopChat.Received != seen) {
   var jump = new Rect(list.center.x - 90f, list.yMax - 30f, 180f, 26f);
   if (Widgets.ButtonText(jump, "RimCoop.ChatNewBelow".Translate())) { scroll.y = bottom; follow = true; seen = CoopChat.Received; }
  }

  var ev = Event.current;
  bool send = ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.Return || ev.keyCode == KeyCode.KeypadEnter);
  if (send) ev.Use();
  if (ev.type == EventType.KeyDown && (ev.keyCode == KeyCode.UpArrow || ev.keyCode == KeyCode.DownArrow) && CoopChat.Sent.Count > 0
   && GUI.GetNameOfFocusedControl() == "RimCoopChatInput") {
   if (recall < 0) recall = CoopChat.Sent.Count;
   recall = Mathf.Clamp(recall + (ev.keyCode == KeyCode.UpArrow ? -1 : 1), 0, CoopChat.Sent.Count);
   text = recall < CoopChat.Sent.Count ? CoopChat.Sent[recall] : "";
   ev.Use();
  }
  GUI.SetNextControlName("RimCoopChatInput");
  string typed = Widgets.TextField(input, text, CoopChat.MaxLength);
  if (typed != text) { text = typed; recall = -1; }
  if (!focused) { UI.FocusControl("RimCoopChatInput", this); focused = true; }
  if (Widgets.ButtonText(new Rect(inRect.xMax - 100f, input.y, 100f, 32f), "RimCoop.ChatSend".Translate()) || send) {
   if (text.Trim().Length > 0) { CoopChat.Send(text); text = ""; recall = -1; follow = true; }
   else Close();
  }
  GUI.color = CoopUi.Subtle;
  Text.Font = GameFont.Tiny;
  Widgets.Label(hint, "RimCoop.ChatKeys".Translate());
  Text.Font = GameFont.Small;
  GUI.color = Color.white;
 }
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

/// <summary>Enter on the map (when nothing else took the key) opens the chat line.</summary>
[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.HandleLowPriorityInput))]
static class CoopChatKeyPatch {
 static void Prefix() {
  var ev = Event.current;
  if (ev == null || ev.type != EventType.KeyDown || (ev.keyCode != KeyCode.Return && ev.keyCode != KeyCode.KeypadEnter) || !CoopChat.Active) return;
  if (Find.WindowStack.IsOpen<Dialog_CoopChat>() || Find.WindowStack.WindowsForcePause || GUIUtility.keyboardControl != 0) return;
  Find.WindowStack.Add(new Dialog_CoopChat());
  ev.Use();
 }
}
}
