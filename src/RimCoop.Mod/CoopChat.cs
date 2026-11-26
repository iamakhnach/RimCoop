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
 sealed class Line { public string Author = "", Text = ""; public float At; }
 sealed class Ping { public int Map; public IntVec3 Cell; public string Author = ""; public float At; }

 static readonly List<Line> lines = new List<Line>();
 static readonly List<Ping> pings = new List<Ping>();
 const float LineSeconds = 20f, PingSeconds = 8f;

 internal static string LastPing => pings.Count == 0 ? "-" : pings[pings.Count - 1].Author + "@" + pings[pings.Count - 1].Cell;
 internal static IReadOnlyList<(string author, string text)> History => lines.Select(l => (l.Author, l.Text)).ToList();

 internal static string Clean(string text) {
  text = new string((text ?? "").Where(c => !char.IsControl(c)).ToArray()).Trim();
  // Rich text tags would let one player restyle every message.
  text = text.Replace('<', '‹').Replace('>', '›');
  return text.Length > MaxLength ? text.Substring(0, MaxLength) : text;
 }

 internal static void Send(string text) {
  text = Clean(text);
  if (text.Length == 0) return;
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
  lines.Add(new Line { Author = author, Text = text, At = Time.realtimeSinceStartup });
  while (lines.Count > 100) lines.RemoveAt(0);
  Log.Message("[RimCoop] Chat " + author + ": " + text);
  if (!Session.IsLocalScope(c.Scope)) SoundDefOf.Tick_High.PlayOneShotOnCamera();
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

 internal static void DrawOverlay() {
  float now = Time.realtimeSinceStartup;
  var map = Find.CurrentMap;
  if (map != null) {
   foreach (var p in pings) {
    if (p.Map != map.uniqueID) continue;
    Vector2 screen = (p.Cell.ToVector3Shifted() + new Vector3(0f, 0f, 1.3f)).MapToUIPosition();
    GenMapUI.DrawThingLabel(screen, p.Author, Color.yellow);
   }
  }
  var recent = lines.Where(l => now - l.At < LineSeconds).Skip(Math.Max(0, lines.Count - 6)).ToList();
  if (recent.Count == 0 || Find.WindowStack.IsOpen<Dialog_CoopChat>()) return;
  Text.Font = GameFont.Small;
  float width = 520f, y = UI.screenHeight - 120f - recent.Count * 24f;
  foreach (var l in recent) {
   float alpha = Mathf.Clamp01((LineSeconds - (now - l.At)) / 3f);
   var rect = new Rect(12f, y, width, 24f);
   GUI.color = new Color(0f, 0f, 0f, 0.45f * alpha);
   GUI.DrawTexture(rect, BaseContent.WhiteTex);
   GUI.color = new Color(1f, 1f, 1f, alpha);
   Widgets.Label(new Rect(rect.x + 6f, rect.y + 2f, rect.width - 12f, rect.height), l.Author.Colorize(ColoredText.NameColor) + ": " + l.Text);
   y += 24f;
  }
  GUI.color = Color.white;
 }

 internal static bool Active => Session.LockstepInputActive && Current.ProgramState == ProgramState.Playing;
}

/// <summary>The chat line: Enter sends, Escape closes. Shows recent messages above the input.</summary>
internal sealed class Dialog_CoopChat : Window {
 string text = "";
 bool focused;
 Vector2 scroll;
 public override Vector2 InitialSize => new Vector2(560f, 340f);
 public Dialog_CoopChat() { closeOnClickedOutside = true; doCloseX = true; absorbInputAroundWindow = false; preventCameraMotion = false; forcePause = false; draggable = true; }
 protected override void SetInitialSizeAndPosition() { windowRect = new Rect(12f, UI.screenHeight - InitialSize.y - 80f, InitialSize.x, InitialSize.y); }

 public override void DoWindowContents(Rect inRect) {
  Text.Font = GameFont.Small;
  var history = CoopChat.History;
  var list = new Rect(inRect.x, inRect.y, inRect.width, inRect.height - 40f);
  float height = Math.Max(list.height, history.Count * 24f);
  Widgets.BeginScrollView(list, ref scroll, new Rect(0f, 0f, list.width - 16f, height));
  float y = height - history.Count * 24f;
  foreach (var (author, line) in history) { Widgets.Label(new Rect(0f, y, list.width - 16f, 24f), author.Colorize(ColoredText.NameColor) + ": " + line); y += 24f; }
  Widgets.EndScrollView();
  if (Event.current.type == EventType.Layout && history.Count > 0) scroll.y = height;
  bool send = Event.current.type == EventType.KeyDown && (Event.current.keyCode == KeyCode.Return || Event.current.keyCode == KeyCode.KeypadEnter);
  if (send) Event.current.Use();
  GUI.SetNextControlName("RimCoopChatInput");
  text = Widgets.TextField(new Rect(inRect.x, inRect.yMax - 32f, inRect.width - 110f, 32f), text, CoopChat.MaxLength);
  if (!focused) { UI.FocusControl("RimCoopChatInput", this); focused = true; }
  if (Widgets.ButtonText(new Rect(inRect.xMax - 100f, inRect.yMax - 32f, 100f, 32f), "RimCoop.ChatSend".Translate()) || send) {
   if (text.Trim().Length > 0) { CoopChat.Send(text); text = ""; }
   else Close();
  }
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
