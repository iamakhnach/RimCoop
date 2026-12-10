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
  // The window's name first ("@Type": each player reads it in their own language), then its text. A
  // confirmation box is read from its own fields, any other window from what it draws.
  var lines = new List<string> { "@" + top.GetType().Name };
  if (top is Dialog_MessageBox box) { lines.Add(box.title ?? ""); lines.Add(box.text.ToString()); }
  else lines.AddRange(drawn.Count > 0 ? drawn : drawing);
  return Join("window", lines);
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

/// <summary>
/// The guest's card with what the host has open: a header naming the menu or window and saying it is only for
/// looking, then the entries of a menu as rows, or a window's text with short labels apart from paragraphs.
/// The card is as tall as its content, up to the screen.
/// </summary>
internal sealed class Window_HostPeek : Window {
 const float Width = 440f, Header = 66f, Pad = 14f, ShortLine = 34;
 string source = "", title = "";
 bool menu;
 string[] lines = Array.Empty<string>();
 float[] heights = Array.Empty<float>();
 float total;
 Vector2 scroll;

 public Window_HostPeek() {
  layer = WindowLayer.Super; absorbInputAroundWindow = false; closeOnClickedOutside = false; closeOnCancel = false; closeOnAccept = false;
  doCloseX = false; doCloseButton = false; preventCameraMotion = false; draggable = true; forcePause = false; soundAppear = null; soundClose = null;
 }

 public override Vector2 InitialSize => new Vector2(Width, 300f);
 protected override float Margin => 0f;
 protected override void SetInitialSizeAndPosition() => windowRect = new Rect(12f, 90f, InitialSize.x, InitialSize.y);

 internal void Set(string peek) {
  if (peek == source) return;
  source = peek;
  var parts = peek.Split('\n');
  menu = parts[0] == "menu";
  var body = parts.Skip(1).ToList();
  // A window starts with its name.
  title = CoopUi.T("Peek.Choice");
  if (!menu && body.Count > 0) { title = Named(body[0]); body.RemoveAt(0); }
  lines = body.Where(l => l != title).ToArray();
  heights = Array.Empty<float>();
  scroll = Vector2.zero;
 }

 static string Named(string line) {
  if (line.Length < 2 || line[0] != '@') return line;
  string key = "RimCoop.Peek.Win." + line.Substring(1);
  return key.CanTranslate() ? key.Translate().ToString() : line.Substring(1).Replace("Dialog_", "").Replace("Page_", "");
 }

 bool Paragraph(int i) => !menu && lines[i].Length > ShortLine;

 void Measure(float width) {
  Text.Font = GameFont.Small;
  heights = new float[lines.Length];
  total = 0f;
  for (int i = 0; i < lines.Length; i++) {
   heights[i] = Text.CalcHeight(lines[i], width - 24f) + (Paragraph(i) ? 6f : 10f);
   total += heights[i] + 3f;
  }
 }

 public override void DoWindowContents(Rect rect) {
  var font = Text.Font; var anchor = Text.Anchor;
  float width = rect.width - 2f * Pad - 16f;
  if (heights.Length != lines.Length) Measure(width);
  float wanted = Mathf.Clamp(Header + total + 2f * Pad, 130f, Mathf.Max(200f, UI.screenHeight - 200f));
  if (Math.Abs(windowRect.height - wanted) > 1f) windowRect.height = wanted;

  // The header: whose choice this is, the name of the menu or window, "read only".
  Widgets.DrawBoxSolid(new Rect(0f, 0f, rect.width, Header), new Color(CoopUi.Accent.r, CoopUi.Accent.g, CoopUi.Accent.b, 0.12f));
  Widgets.DrawBoxSolid(new Rect(0f, Header - 2f, rect.width, 2f), CoopUi.Accent);
  var badge = new Rect(rect.width - Pad - 116f, 10f, 116f, 22f);
  Widgets.DrawBoxSolid(badge, new Color(0f, 0f, 0f, 0.35f));
  Text.Font = GameFont.Tiny; Text.Anchor = TextAnchor.MiddleCenter; GUI.color = CoopUi.Subtle;
  Widgets.Label(badge, CoopUi.T("Peek.ReadOnly"));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = CoopUi.Accent;
  Widgets.Label(new Rect(Pad, 12f, badge.x - Pad - 6f, 18f), CoopUi.T(menu ? "Peek.Menu" : "Peek.Window"));
  Text.Font = GameFont.Medium; GUI.color = Color.white;
  Widgets.Label(new Rect(Pad, 30f, rect.width - 2f * Pad, 32f), title.Truncate(rect.width - 2f * Pad));
  Text.Font = GameFont.Small;

  var area = new Rect(Pad, Header + Pad - 4f, rect.width - 2f * Pad, rect.height - Header - 2f * Pad + 8f);
  Widgets.BeginScrollView(area, ref scroll, new Rect(0f, 0f, width, total));
  float y = 0f;
  for (int i = 0; i < lines.Length; i++) {
   var row = new Rect(0f, y, width, heights[i]);
   y += heights[i] + 3f;
   if (row.yMax < scroll.y || row.y > scroll.y + area.height) continue;
   if (Paragraph(i)) {
    GUI.color = CoopUi.Subtle;
    Widgets.Label(new Rect(row.x + 2f, row.y + 3f, width - 4f, row.height), lines[i]);
    GUI.color = Color.white;
    continue;
   }
   Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, menu ? 0.07f : 0.045f));
   if (menu) Widgets.DrawBoxSolid(new Rect(row.x, row.y, 3f, row.height), CoopUi.Accent);
   Widgets.Label(new Rect(row.x + 12f, row.y + 5f, width - 24f, row.height), lines[i]);
  }
  Widgets.EndScrollView();
  Text.Font = font; Text.Anchor = anchor;
 }
}

[HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) })]
static class HostPeekLabelPatch {
 static void Postfix(string label) => HostPeek.Drew(label);
}
}
