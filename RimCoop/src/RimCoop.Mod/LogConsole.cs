using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using UnityEngine;
using Verse;
using static RimCoop.CoopUi;

namespace RimCoop {
/// <summary>
/// The game's debug log window drawn anew: filters with counts, a search box, RimCoop's lines only, a colour stripe per
/// kind, repeat badges and a details pane with its own copy button. Everything the game's window does is kept (clear,
/// copy all, trace size, auto-open, pause on error, the draggable details pane, selectable text), and it uses the game's
/// own state, so auto-open and "show the last error" work as before. Only on this player's screen. With the setting off,
/// or if drawing fails, the game's window is drawn. It has two themes: the game's buttons and colours, or those of the mod window.
/// </summary>
[HarmonyPatch(typeof(EditWindow_Log), nameof(EditWindow_Log.DoWindowContents))]
static class LogConsolePatch {
 static bool failed;

 static readonly FieldInfo? Drawing = AccessTools.Field(typeof(Window), "windowDrawing");

 // The window draws its background and close button through this; the game's own unless the mod's theme is on.
 static void Frame(Window window) {
  if (Drawing?.GetValue(window) is IWindowDrawing game && game is not ModFrame) {
   Drawing.SetValue(window, new ModFrame(game, () => failed || !RimCoopSettings.Current.prettyConsole || LogConsole.GameTheme, closeInContents: true));
   Enlarge(window);
  }
 }

 // The game opens the log small for these columns and buttons; once per window, so the player's own resize stays.
 static void Enlarge(Window window) {
  var r = window.windowRect;
  float width = Mathf.Max(r.width, Mathf.Min(1280f, UI.screenWidth * 0.72f)), height = Mathf.Max(r.height, UI.screenHeight * 0.75f);
  window.windowRect = new Rect((UI.screenWidth - width) / 2f, (UI.screenHeight - height) / 2f, width, height).Rounded();
 }

 static bool Prefix(EditWindow_Log __instance, Rect inRect) {
  if (failed || !RimCoopSettings.Current.prettyConsole) return true;
  var anchor = Text.Anchor; var font = Text.Font; var color = GUI.color;
  try { __instance.optionalTitle = null; Frame(__instance); LogConsole.Draw(inRect); return false; }
  catch (Exception e) {
   // An "ExitGUIException" is Unity's own way out of a frame, not a failure.
   if (e is ExitGUIException) throw;
   failed = true;
   __instance.optionalTitle = "Debug log";
   Log.Warning("[RimCoop] The console could not be drawn, the game's own is used: " + e);
   return true;
  } finally { Text.Anchor = anchor; Text.Font = font; GUI.color = color; }
 }
}

[StaticConstructorOnStartup]
internal static class LogConsole {
 static readonly AccessTools.FieldRef<LogMessage?> selected = AccessTools.StaticFieldRefAccess<LogMessage?>(AccessTools.Field(typeof(EditWindow_Log), "selectedMessage"));
 static readonly AccessTools.FieldRef<Vector2> listScroll = AccessTools.StaticFieldRefAccess<Vector2>(AccessTools.Field(typeof(EditWindow_Log), "messagesScrollPosition"));
 static readonly AccessTools.FieldRef<Vector2> detailScroll = AccessTools.StaticFieldRefAccess<Vector2>(AccessTools.Field(typeof(EditWindow_Log), "detailsScrollPosition"));
 static readonly AccessTools.FieldRef<float> detailHeight = AccessTools.StaticFieldRefAccess<float>(AccessTools.Field(typeof(EditWindow_Log), "detailsPaneHeight"));
 static readonly AccessTools.FieldRef<bool> autoOpen = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(EditWindow_Log), "canAutoOpen"));
 static readonly AccessTools.FieldRef<bool> showErrors = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(EditWindow_Log), "showErrors"));
 static readonly AccessTools.FieldRef<bool> showWarnings = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(EditWindow_Log), "showWarnings"));
 static readonly AccessTools.FieldRef<bool> showMessages = AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field(typeof(EditWindow_Log), "showMessages"));
 static readonly MethodInfo? clearAll = AccessTools.Method(typeof(EditWindow_Log), "ClearAll");

 static readonly Color InfoColor = new Color(0.55f, 0.66f, 0.78f);
 static readonly Color WarnColor = new Color(0.98f, 0.79f, 0.28f);
 static readonly Color ErrorColor = new Color(0.96f, 0.40f, 0.38f);

 internal static readonly string[] Themes = { "Game", "Mod" };
 internal static bool GameTheme => RimCoopSettings.Current.consoleTheme == 0;
 // RimWorld's tiny font breaks up at an interface scale below 1: the RimCoop style writes in the small one.
 static GameFont Fine => GameTheme ? GameFont.Tiny : GameFont.Small;
 // Buttons of the RimCoop style are taller and lettered larger than the game's.
 static float H => GameTheme ? 28f : 36f;
 const int ButtonFont = 17;
 static float ButtonTextWidth(string label) {
  var font = Text.Font;
  Text.Font = GameTheme ? GameFont.Tiny : GameFont.Small;
  var style = Text.CurFontStyle; int size = style.fontSize;
  if (!GameTheme) style.fontSize = ButtonFont;
  float width = Text.CalcSize(label).x;
  style.fontSize = size; Text.Font = font;
  return width;
 }
 static Color Ink => GameTheme ? Color.white : ModTheme.Text;
 static Color Accent => GameTheme ? CoopUi.Accent : ModTheme.Amber;
 static Color Subtle => GameTheme ? CoopUi.Subtle : ModTheme.Muted;

 /// <summary>A filled mark: square as in the game, rounded in the mod's theme.</summary>
 static void Box(Rect r, Color color) { if (GameTheme) Widgets.DrawBoxSolid(r, color); else ModTheme.Rounded(r, color, 5f); }

 /// <summary>The ground of a part of the window: the game's menu section, or a panel of the mod window.</summary>
 static void Card(Rect r, Color color) { if (GameTheme) Widgets.DrawMenuSection(r); else ModTheme.Rounded(r, color, 8f); }

 static LogMessage? jumpTo;
 static bool atEnd = true, toEnd;
 static string search = "";
 static bool onlyRimCoop, dragging;
 static float viewHeight, heightsWidth;
 static int lastCount;
 static LogMessage? lastNewest;
 static readonly Dictionary<LogMessage, float> heights = new Dictionary<LogMessage, float>();

 static Color ColorOf(LogMessageType type) => type == LogMessageType.Error ? ErrorColor : type == LogMessageType.Warning ? WarnColor : InfoColor;

 internal static void Draw(Rect rect) {
  var all = Log.Messages.ToList();
  int infos = 0, warns = 0, errors = 0;
  foreach (var m in all) if (m.type == LogMessageType.Error) errors++; else if (m.type == LogMessageType.Warning) warns++; else infos++;

  Header(new Rect(rect.x, rect.y, rect.width - 34f, 46f));
  rect.yMin += 54f;

  // The toolbar card: what is shown on the first line, what can be done on the second.
  var bar = new Rect(rect.x, rect.y, rect.width, 2f * H + 28f);
  Card(bar, ModTheme.Panel);
  float x = bar.x + 8f, y = bar.y + 10f, right = bar.xMax - 8f;
  if (Chip(ref x, y, T("Log.Info") + "  " + infos, showMessages(), InfoColor)) showMessages() = !showMessages();
  if (Chip(ref x, y, T("Log.Warnings") + "  " + warns, showWarnings(), WarnColor)) showWarnings() = !showWarnings();
  if (Chip(ref x, y, T("Log.Errors") + "  " + errors, showErrors(), ErrorColor)) showErrors() = !showErrors();
  if (Chip(ref x, y, T("Log.OnlyRimCoop"), onlyRimCoop, Accent)) onlyRimCoop = !onlyRimCoop;
  var box = new Rect(x + 6f, y, Mathf.Max(80f, right - x - 6f - (search.Length > 0 ? H + 2f : 0f)), H);
  Text.Font = GameFont.Small;
  search = SearchField(box, search);
  if (search.Length == 0) {
   GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(box.x + 8f, box.y, box.width - 8f, box.height), T("Log.Search"));
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  } else { float cx = box.xMax + 4f; if (Chip(ref cx, y, "×", false, Accent, H - 2f, action: true)) { search = ""; GUI.FocusControl(null); } }

  // Second line: what can be done.
  y += H + 10f; x = bar.x + 8f;
  if (Chip(ref x, y, T("Log.Clear"), false, Accent, action: true)) { Log.Clear(); clearAll?.Invoke(null, null); heights.Clear(); }
  if (Chip(ref x, y, T("Log.CopyAll"), false, Accent, action: true)) CopyAll(all);
  x += 8f;
  Widgets.DrawBoxSolid(new Rect(x, y + 5f, 1f, H - 10f), new Color(1f, 1f, 1f, 0.14f));
  x += 9f;
  if (Chip(ref x, y, Mark(autoOpen()) + T("Log.AutoOpen"), autoOpen(), Accent)) autoOpen() = !autoOpen();
  if (Chip(ref x, y, Mark(DebugSettings.pauseOnError) + T("Log.PauseOnError"), DebugSettings.pauseOnError, Accent)) DebugSettings.pauseOnError = !DebugSettings.pauseOnError;
  // The details sizes stand at the right edge.
  Text.Font = Fine;
  float lw = Text.CalcSize(T("Log.Trace")).x + 8f;
  x = Mathf.Max(x + 8f, right - lw - 3f * (H + 6f));
  GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(x, y, lw, H), T("Log.Trace"));
  x += lw; GUI.color = Color.white; Text.Anchor = TextAnchor.UpperLeft;
  // A size opens the details pane (of the newest line shown, if none is picked); the lit one pressed again closes it.
  bool open = false, close = false;
  foreach (var (name, size) in new[] { ("S", 100f), ("M", 300f), ("L", 700f) }) {
   bool lit = selected() != null && Mathf.Abs(detailHeight() - size) < 1f;
   if (!Chip(ref x, y, name, lit, Accent, H + 2f)) continue;
   if (lit) close = true; else { detailHeight() = size; open = true; }
  }
  y = bar.yMax + 8f;

  var error = errors > 0 ? all.LastOrDefault(m => m.type == LogMessageType.Error) : null;
  if (error != null) { ErrorBanner(new Rect(rect.x, y, rect.width, H + 2f), error); y += H + 10f; }

  var shown = all.Where(Visible).ToList();
  var sel = selected();
  if (close || sel != null && !shown.Contains(sel)) selected() = sel = null;
  if (open && sel == null && shown.Count > 0) { selected() = sel = shown[shown.Count - 1]; detailScroll() = Vector2.zero; }
  float footHeight = GameTheme ? 22f : H;
  var body = new Rect(rect.x, y, rect.width, rect.yMax - y - footHeight - 2f);
  Text.Font = Fine; GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  var foot = new Rect(rect.x + 4f, rect.yMax - footHeight, rect.width - 30f, footHeight);
  Widgets.Label(foot, T("Log.Shown", shown.Count.ToString(), all.Count.ToString()));
  Text.Anchor = TextAnchor.MiddleRight;
  Widgets.Label(foot, T("Log.Hint"));
  if (!atEnd) {
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   float ex = foot.x + 180f;
   if (Chip(ref ex, foot.y + (footHeight - H) / 2f, T("Log.ToEnd"), true, Accent)) toEnd = true;
  }
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white; Text.Font = GameFont.Small;
  float details = sel == null ? 0f : Mathf.Clamp(detailHeight(), 60f, Mathf.Max(60f, body.height - 80f));
  Listing(new Rect(body.x, body.y, body.width, body.height - details - (sel == null ? 0f : 8f)), shown);
  if (sel != null) Details(new Rect(body.x, body.yMax - details, body.width, details), sel, body);
 }

 static bool Visible(LogMessage m) {
  if (m.type == LogMessageType.Error ? !showErrors() : m.type == LogMessageType.Warning ? !showWarnings() : !showMessages()) return false;
  if (onlyRimCoop && (m.text ?? "").IndexOf("RimCoop", StringComparison.OrdinalIgnoreCase) < 0) return false;
  return search.Length == 0 || (m.text ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
 }

 /// <summary>A toggle or button: lit in its colour when on. Moves <paramref name="x"/> past it.</summary>
 static bool Chip(ref float x, float y, string label, bool on, Color color, float width = 0f, bool action = false) {
  Text.Font = GameTheme ? GameFont.Tiny : GameFont.Small;
  if (width <= 0f) width = ButtonTextWidth(label) + (GameTheme ? 22f : 30f);
  var r = new Rect(x, y, width, H);
  x += width + 4f;
  bool over = Mouse.IsOver(r), pressed;
  if (GameTheme) {
   // The game's own button; a switch that is off is greyed, one that is on has a line in its colour.
   GUI.color = on || action ? Color.white : new Color(0.62f, 0.62f, 0.62f);
   pressed = Widgets.ButtonText(r, label);
   GUI.color = Color.white;
   if (on) Widgets.DrawBoxSolid(new Rect(r.x + 3f, r.yMax - 4f, r.width - 6f, 2f), color);
  } else {
   // The very button of the minimap.
   var style = Text.CurFontStyle; int size = style.fontSize;
   style.fontSize = ButtonFont;
   pressed = MiniMap.ThemeButton(r, label, on);
   style.fontSize = size;
  }
  Text.Font = GameFont.Small;
  return pressed;
 }

 static string SearchField(Rect r, string text) {
  if (GameTheme) return Widgets.TextField(r, text);
  ModTheme.Rounded(r, ModTheme.Head, 5f);
  var style = new GUIStyle(Text.CurTextFieldStyle);
  foreach (var state in new[] { style.normal, style.hover, style.focused, style.active }) { state.background = null; state.textColor = ModTheme.Text; }
  return GUI.TextField(r, text, style);
 }

 const float TimeW = 62f, SourceLeft = 82f, SourceW = 118f, TextLeft = 210f, BadgeW = 46f, MaxRow = 56f;

 /// <summary>The message's time, which the game keeps to itself: read from its full line, "[hh:mm:ss] text".</summary>
 static string TimeOf(LogMessage m) {
  var line = m.ToString();
  int open = line.IndexOf('[');
  return open >= 0 && line.Length >= open + 10 && line[open + 9] == ']' ? line.Substring(open + 1, 8) : "";
 }

 /// <summary>A switch's state before its name.</summary>
 static string Mark(bool on) => on ? "✓ " : "";

 static string Short(LogMessage m) { var t = m.text ?? ""; return t.Length > 600 ? t.Substring(0, 600) : t; }

 /// <summary>A line without its "[who]" tag, and who wrote it (the game when there is no tag).</summary>
 static string Body(LogMessage m, out string source) {
  var text = Short(m);
  int end = text.StartsWith("[", StringComparison.Ordinal) ? text.IndexOf(']') : -1;
  if (end < 2 || end > 40) { source = "RimWorld"; return text; }
  source = text.Substring(1, end - 1);
  return text.Substring(end + 1).TrimStart();
 }

 static void Pill(Rect r, string source) {
  bool ours = source.StartsWith("RimCoop", StringComparison.Ordinal);
  var color = ours ? Accent : source == "RimWorld" ? new Color(0.62f, 0.62f, 0.66f) : InfoColor;
  Text.Font = Fine;
  // The small font needs a taller tag, or its letters stand on the top edge.
  var pill = new Rect(r.x, GameTheme ? r.y : r.y - 1f, Mathf.Min(r.width, Text.CalcSize(source).x + 14f), GameTheme ? r.height : r.height + 4f);
  Box(pill, new Color(color.r, color.g, color.b, 0.16f));
  GUI.color = color; Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(pill, source.Truncate(pill.width - 4f));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  if (Mouse.IsOver(pill)) TooltipHandler.TipRegion(pill, source);
 }

 /// <summary>What is searched for, lit inside the line.</summary>
 static string Marked(string text) {
  if (search.Length == 0 || text.IndexOf('<') >= 0) return text;
  var sb = new StringBuilder();
  int from = 0, at;
  while ((at = text.IndexOf(search, from, StringComparison.OrdinalIgnoreCase)) >= 0) {
   sb.Append(text, from, at - from).Append("<color=#ffd24a>").Append(text, at, search.Length).Append("</color>");
   from = at + search.Length;
  }
  return sb.Append(text, from, text.Length - from).ToString();
 }

 static void Header(Rect r) {
  // The band runs to the window's edge, under the close bracket, so the bracket is drawn here, after the band.
  if (!GameTheme) {
   var band = new Rect(r.x, r.y - 4f, r.width + 34f, r.height + 8f);
   ModTheme.Rounded(band, ModTheme.Head, 8f);
   if (ModFrame.Bracket(new Rect(band.xMax - 44f, band.y + 10f, 34f, 34f))) Find.WindowStack.TryRemove(typeof(EditWindow_Log));
  }
  LoadingMascot.Draw(new Rect(r.x, r.y, 56f, r.height), LoadingMascot.Scene.Signal);
  Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.UpperLeft;
  Widgets.Label(new Rect(r.x + 66f, r.y - 1f, r.width - 66f, 30f), T("Log.Title"));
  Text.Font = Fine; GUI.color = Subtle;
  Widgets.Label(new Rect(r.x + 66f, r.y + 26f, r.width - 66f, 22f), "RimWorld " + RimWorld.VersionControl.CurrentVersionStringWithRev + " · " + T("Log.Mods", LoadedModManager.RunningModsListForReading.Count.ToString()));
  GUI.color = Color.white; Text.Font = GameFont.Small;
  if (GameTheme) Widgets.DrawBoxSolid(new Rect(r.x, r.yMax + 2f, r.width + 34f, 1f), new Color(1f, 1f, 1f, 0.2f));
 }

 /// <summary>The newest error, in sight wherever the list is scrolled; "Show" goes to it.</summary>
 static void ErrorBanner(Rect r, LogMessage error) {
  Widgets.DrawBoxSolid(r, new Color(ErrorColor.r, ErrorColor.g, ErrorColor.b, 0.16f));
  Widgets.DrawBoxSolid(new Rect(r.x, r.y, 3f, r.height), ErrorColor);
  Text.Font = GameTheme ? GameFont.Tiny : GameFont.Small;
  float bx = r.xMax - ButtonTextWidth(T("Log.Show")) - (GameTheme ? 28f : 36f);
  Text.Font = Fine;
  float textWidth = bx - r.x - 18f;
  var first = (error.text ?? "").Split('\n')[0];
  if (first.Length > 300) first = first.Substring(0, 300);
  GUI.color = Color.Lerp(ErrorColor, Color.white, 0.45f); Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(r.x + 12f, r.y, textWidth, r.height), (T("Log.LastError") + " " + first).Truncate(textWidth));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  if (Chip(ref bx, r.y + 1f, T("Log.Show"), true, ErrorColor)) {
   showErrors() = true; search = ""; onlyRimCoop = false;
   selected() = error; detailScroll() = Vector2.zero; jumpTo = error;
  }
 }

 static void Listing(Rect r, List<LogMessage> shown) {
  Card(r, ModTheme.Panel);
  var columns = new Rect(r.x, r.y, r.width, 22f);
  if (GameTheme) Widgets.DrawBoxSolid(columns, new Color(1f, 1f, 1f, 0.045f));
  else ModTheme.Rounded(columns, ModTheme.Head, 8f);
  Text.Font = Fine; GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(columns.x + 12f, columns.y, TimeW, columns.height), T("Log.Time"));
  Widgets.Label(new Rect(columns.x + SourceLeft, columns.y, SourceW, columns.height), T("Log.Source"));
  Widgets.Label(new Rect(columns.x + TextLeft, columns.y, columns.width - TextLeft, columns.height), T("Log.Message"));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  var frame = r;
  r.yMin += 22f;
  float width = r.width - 16f, textWidth = width - TextLeft - BadgeW - 6f;
  if (Mathf.Abs(width - heightsWidth) > 0.5f || heights.Count > 4000) { heights.Clear(); heightsWidth = width; }
  Text.Font = Fine;
  float total = 0f;
  foreach (var m in shown) {
   if (!heights.TryGetValue(m, out float h)) heights[m] = h = Mathf.Clamp(Text.CalcHeight(Body(m, out _), textWidth) + 12f, 30f, MaxRow);
   total += h;
  }
  // New lines arrived while the list stood at its end: follow them.
  var newest = shown.Count > 0 ? shown[shown.Count - 1] : null;
  if ((newest != lastNewest || shown.Count != lastCount) && listScroll().y >= viewHeight - r.height - 30f) listScroll().y = Mathf.Max(0f, total - r.height);
  lastNewest = newest; lastCount = shown.Count; viewHeight = total;
  if (toEnd) { listScroll().y = Mathf.Max(0f, total - r.height); toEnd = false; }
  if (jumpTo != null) {
   float at = 0f;
   foreach (var m in shown) { if (m == jumpTo) { listScroll().y = Mathf.Clamp(at - r.height / 3f, 0f, Mathf.Max(0f, total - r.height)); break; } at += heights[m]; }
   jumpTo = null;
  }
  atEnd = listScroll().y >= total - r.height - 30f;

  if (shown.Count == 0) {
   GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleCenter; Text.Font = GameFont.Small;
   Widgets.Label(r, T("Log.NoMatches"));
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
   return;
  }
  Widgets.BeginScrollView(r, ref listScroll(), new Rect(0f, 0f, width, total));
  float top = 0f, from = listScroll().y - MaxRow, to = listScroll().y + r.height;
  for (int i = 0; i < shown.Count; i++) {
   var m = shown[i];
   float h = heights[m];
   var row = new Rect(0f, top, width, h);
   top += h;
   if (row.y < from || row.y > to) continue;
   var kind = ColorOf(m.type);
   bool isSelected = selected() == m;
   if (!GameTheme) ModTheme.Rounded(new Rect(row.x + 2f, row.y + 1f, row.width - 4f, row.height - 2f), ModTheme.Card, 6f);
   if (isSelected && GameTheme) Widgets.DrawHighlightSelected(row);
   else if (isSelected) Widgets.DrawBoxSolid(row, new Color(Accent.r, Accent.g, Accent.b, 0.20f));
   else if (m.type == LogMessageType.Error) Widgets.DrawBoxSolid(row, new Color(kind.r, kind.g, kind.b, 0.10f));
   else if (m.type == LogMessageType.Warning) Widgets.DrawBoxSolid(row, new Color(kind.r, kind.g, kind.b, 0.06f));
   if (GameTheme) Widgets.DrawBoxSolid(new Rect(row.x, row.yMax - 1f, row.width, 1f), new Color(1f, 1f, 1f, 0.055f));
   if (Mouse.IsOver(row)) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.05f));
   Widgets.DrawBoxSolid(new Rect(row.x + 3f, row.y + 6f, 3f, row.height - 12f), kind);
   Text.Font = Fine;
   GUI.color = Subtle;
   Widgets.Label(new Rect(12f, row.y + 6f, TimeW, 20f), TimeOf(m));
   GUI.color = m.type == LogMessageType.Message ? Ink : Color.Lerp(kind, Color.white, 0.25f);
   Widgets.Label(new Rect(TextLeft, row.y + 6f, textWidth, row.height - 8f), Marked(Body(m, out string source)));
   Pill(new Rect(SourceLeft, row.y + 5f, SourceW, 20f), source);
   if (m.repeats > 1) {
    var badge = new Rect(width - BadgeW, row.y + 6f, BadgeW - 6f, 18f);
    Box(badge, new Color(kind.r, kind.g, kind.b, 0.28f));
    GUI.color = Color.white; Text.Anchor = TextAnchor.MiddleCenter;
    Widgets.Label(badge, "×" + m.repeats);
    Text.Anchor = TextAnchor.UpperLeft;
   }
   GUI.color = Color.white;
   if (Event.current.type == EventType.MouseDown && Mouse.IsOver(row)) {
    if (Event.current.button == 1) selected() = null;
    else if (selected() != m) { selected() = m; detailScroll() = Vector2.zero; GUI.FocusControl(null); }
    Event.current.Use();
   }
  }
  Widgets.EndScrollView();
  GUI.color = new Color(1f, 1f, 1f, GameTheme ? 0.10f : 0f);
  Widgets.DrawBox(frame);
  GUI.color = Color.white; Text.Font = GameFont.Small;
 }

 static void Details(Rect r, LogMessage m, Rect body) {
  // The line above the pane is dragged to size it, as in the game's window.
  var grip = new Rect(r.x, r.y - 8f, r.width, 8f);
  Widgets.DrawBoxSolid(new Rect(grip.x, grip.center.y - 1f, grip.width, 2f), Mouse.IsOver(grip) || dragging ? Accent : new Color(1f, 1f, 1f, 0.12f));
  var e = Event.current;
  if (e.type == EventType.MouseDown && Mouse.IsOver(grip)) { dragging = true; e.Use(); }
  if (e.rawType == EventType.MouseUp) dragging = false;
  if (dragging) detailHeight() = Mathf.Clamp(Mathf.Round(body.yMax - e.mousePosition.y), 60f, Mathf.Max(60f, body.height - 80f));

  Card(r, ModTheme.Panel);
  if (!GameTheme) ModTheme.Rounded(new Rect(r.x, r.y, r.width, H + 4f), ModTheme.Head, 8f);
  var kind = ColorOf(m.type);
  Widgets.DrawBoxSolid(new Rect(r.x, r.y, 3f, r.height), kind);
  float x = r.x + 10f;
  Text.Font = Fine; GUI.color = kind; Text.Anchor = TextAnchor.MiddleLeft;
  string head = T(m.type == LogMessageType.Error ? "Log.Error" : m.type == LogMessageType.Warning ? "Log.Warning" : "Log.Message") + " · " + TimeOf(m) + (m.repeats > 1 ? " · ×" + m.repeats : "");
  float hw = Text.CalcSize(head).x + 10f;
  Widgets.Label(new Rect(x, r.y + 2f, hw, H), head);
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  float bx = r.xMax - ButtonTextWidth(T("Log.CopyOne")) - (GameTheme ? 26f : 34f);
  if (Chip(ref bx, r.y + 3f, T("Log.CopyOne"), false, Accent, action: true)) GUIUtility.systemCopyBuffer = m.text + "\n" + m.StackTrace;

  var area = new Rect(r.x + 8f, r.y + H + 6f, r.width - 12f, r.height - H - 10f);
  if (area.height <= 0f) return;
  string full = m.text + "\n\n" + m.StackTrace;
  if (full.Length > 15000) full = full.Substring(0, 15000);
  var style = new GUIStyle(Text.CurTextAreaReadOnlyStyle) { wordWrap = true };
  float vw = area.width - 16f;
  float th = Mathf.Max(area.height, style.CalcHeight(new GUIContent(full), vw) + 8f);
  Widgets.BeginScrollView(area, ref detailScroll(), new Rect(0f, 0f, vw, th));
  GUI.TextArea(new Rect(0f, 0f, vw, th), full, style);
  Widgets.EndScrollView();
  Text.Font = GameFont.Small;
 }

 static void CopyAll(List<LogMessage> all) {
  var sb = new StringBuilder();
  foreach (var m in all) {
   if (sb.Length != 0) sb.AppendLine();
   sb.AppendLine(m.ToString());
   sb.Append(m.StackTrace);
   if (sb.Length > 0 && sb[sb.Length - 1] != '\n') sb.AppendLine();
  }
  GUIUtility.systemCopyBuffer = sb.ToString();
 }
}
}
