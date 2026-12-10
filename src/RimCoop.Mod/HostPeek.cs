using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Windows and menus above the host's setup page that guests cannot rebuild (drop-down menus, the scenario,
/// xenotype and ideology editors, confirmations, mods' dialogs). The host reads the text the window draws, or
/// the entries of a drop-down menu, and guests see it as a card of their own.
/// </summary>
internal static class HostPeek {
 const int MaxLines = 60, MaxLine = 120, MaxText = 2500;

 // ---- host: what the window draws ----

 static Window? target;
 static int frame;
 static List<string> drawing = new List<string>(), drawn = new List<string>();

 /// <summary>The text for the guests of what lies above <paramref name="page"/> ("" nothing).</summary>
 internal static string Capture(Window page) {
  var top = Find.WindowStack?.Windows.LastOrDefault(w => !(w is ImmediateWindow) && w.GetType().Assembly != typeof(HostPeek).Assembly);
  if (top == null || ReferenceEquals(top, page)) { target = null; return ""; }
  if (top is FloatMenu menu) {
   target = null;
   var options = AccessTools.Field(typeof(FloatMenu), "options")?.GetValue(menu) as IEnumerable<FloatMenuOption>;
   return options == null ? "" : Join("menu", options.Select(o => o.Label));
  }
  if (!ReferenceEquals(top, target)) { target = top; drawing.Clear(); drawn.Clear(); }
  // A confirmation box is read from its own fields; any other window from what it draws, with its name
  // as the last resort so the guest at least knows that something is open.
  if (top is Dialog_MessageBox box) return Join("window", new[] { box.title ?? "", box.text.ToString() });
  var lines = drawn.Count > 0 ? drawn : drawing;
  return lines.Count > 0 ? Join("window", lines) : Join("window", new[] { top.optionalTitle ?? top.GetType().Name.Replace("Dialog_", "").Replace("Page_", "") });
 }

 internal static void Drew(string label) {
  if (target == null || label == null || Event.current?.type != EventType.Repaint || !ReferenceEquals(Find.WindowStack?.currentlyDrawnWindow, target)) return;
  if (frame != Time.frameCount) {
   frame = Time.frameCount;
   var swap = drawn; drawn = drawing; drawing = swap;
   drawing.Clear();
  }
  if (drawing.Count < MaxLines) drawing.Add(label);
 }

 static string Join(string kind, IEnumerable<string> lines) {
  var text = new StringBuilder(kind);
  string last = "";
  int count = 0;
  foreach (var raw in lines) {
   string line = (raw ?? "").StripTags().Replace('\r', ' ').Replace('\n', ' ').Trim();
   if (line.Length == 0 || line == last) continue;
   if (line.Length > MaxLine) line = line.Substring(0, MaxLine - 1) + "…";
   if (++count > MaxLines || text.Length + line.Length + 1 > MaxText) break;
   text.Append('\n').Append(last = line);
  }
  return count > 0 ? text.ToString() : "";
 }

 // ---- guest ----

 static Window_HostPeek? window;

 internal static void Sync(string peek) {
  if (peek.Length == 0) { Close(); return; }
  if (window == null || !Find.WindowStack.IsOpen(window)) {
   window = new Window_HostPeek(); Find.WindowStack.Add(window);
   Log.Message("[RimCoop] Showing what the host has open as text: " + peek.Replace('\n', '|'));
  }
  window.Set(peek);
 }

 internal static void Close() {
  if (window != null && Find.WindowStack != null && Find.WindowStack.IsOpen(window)) Find.WindowStack.TryRemove(window, false);
  window = null;
 }
}

/// <summary>The guest's card with what the host has open.</summary>
internal sealed class Window_HostPeek : Window {
 string source = "";
 bool menu;
 string[] lines = Array.Empty<string>();
 Vector2 scroll;

 public Window_HostPeek() {
  layer = WindowLayer.Super; absorbInputAroundWindow = false; closeOnClickedOutside = false; closeOnCancel = false; closeOnAccept = false;
  doCloseX = false; doCloseButton = false; preventCameraMotion = false; draggable = true; forcePause = false; soundAppear = null; soundClose = null;
 }

 public override Vector2 InitialSize => new Vector2(400f, 440f);
 protected override void SetInitialSizeAndPosition() => windowRect = new Rect(12f, (UI.screenHeight - InitialSize.y) / 2f, InitialSize.x, InitialSize.y);

 internal void Set(string peek) {
  if (peek == source) return;
  source = peek;
  var parts = peek.Split('\n');
  menu = parts[0] == "menu";
  lines = parts.Skip(1).ToArray();
  scroll = Vector2.zero;
 }

 public override void DoWindowContents(Rect rect) {
  Text.Font = GameFont.Small;
  float y = CoopUi.Colored(new Rect(0f, 0f, rect.width, 50f), CoopUi.T(menu ? "Peek.Menu" : "Peek.Window"), CoopUi.Accent) + 2f;
  Text.Font = GameFont.Tiny;
  y += CoopUi.Hint(new Rect(0f, y, rect.width, 40f), CoopUi.T("Peek.Hint")) + 8f;
  Text.Font = GameFont.Small;
  var area = new Rect(0f, y, rect.width, rect.height - y);
  Widgets.DrawBoxSolid(area, new Color(0f, 0f, 0f, 0.28f));
  var inner = area.ContractedBy(6f);
  float width = inner.width - 16f;
  var heights = lines.Select(l => Text.CalcHeight(l, width - 16f) + 8f).ToArray();
  Widgets.BeginScrollView(inner, ref scroll, new Rect(0f, 0f, width, heights.Sum() + 3f * heights.Length));
  float top = 0f;
  for (int i = 0; i < lines.Length; i++) {
   var row = new Rect(0f, top, width, heights[i]);
   Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, menu ? 0.07f : 0.035f));
   if (menu) Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), CoopUi.Accent);
   Widgets.Label(new Rect(row.x + 10f, row.y + 4f, width - 16f, row.height), lines[i]);
   top += heights[i] + 3f;
  }
  Widgets.EndScrollView();
 }
}

[HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) })]
static class HostPeekLabelPatch {
 static void Postfix(string label) => HostPeek.Drew(label);
}
}
