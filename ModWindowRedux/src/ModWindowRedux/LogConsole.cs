using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Text;
using HarmonyLib;
using LudeonTK;
using UnityEngine;
using Verse;
using static ModWindowRedux.Ui;

namespace ModWindowRedux {
/// <summary>
/// The game's debug log window drawn anew: filters with counts, a search box, a colour stripe per
/// kind, repeat badges and a details pane with its own copy button. Everything the game's window does is kept (clear,
/// copy all, trace size, auto-open, pause on error, the draggable details pane, selectable text), and it uses the game's
/// own state, so auto-open and "show the last error" work as before. Only on this player's screen. With the setting off,
/// or if drawing fails, the game's window is drawn. It has two themes: the game's buttons and colours, or those of the mod window. A copy of
/// RimCoop's console (src/RimCoop.Mod/LogConsole.cs); with RimCoop active this mod patches nothing, so only one of the two draws.
/// </summary>
[HarmonyPatch(typeof(EditWindow_Log), nameof(EditWindow_Log.DoWindowContents))]
static class LogConsolePatch {
 static bool failed;

 static readonly FieldInfo? Drawing = AccessTools.Field(typeof(Window), "windowDrawing");

 // The window draws its background and close button through this; the game's own unless the mod's theme is on.
 static void Frame(Window window) {
  if (Drawing?.GetValue(window) is IWindowDrawing game && game is not ModFrame) {
   Drawing.SetValue(window, new ModFrame(game, () => failed || !Config.Current.prettyConsole || LogConsole.GameTheme, closeInContents: true));
   Enlarge(window);
  }
 }

 // The game opens the log small for these columns and buttons; once per window, so the player's own resize stays.
 static void Enlarge(Window window) {
  var r = window.windowRect;
  float width = Mathf.Max(r.width, Mathf.Min(1280f, UI.screenWidth * 0.72f)), height = Mathf.Max(r.height, UI.screenHeight * 0.75f);
  window.windowRect = new Rect((UI.screenWidth - width) / 2f, (UI.screenHeight - height) / 2f, width, height).Rounded();
 }

 // Auto-open is pressed in this window or in the game's own: what it was before the frame tells.
 static void Postfix(bool __state) { if (LogAutoOpen.On != __state) LogAutoOpen.Save(); }

 static bool Prefix(EditWindow_Log __instance, Rect inRect, out bool __state) {
  __state = LogAutoOpen.On;
  if (failed || !Config.Current.prettyConsole) return true;
  var anchor = Text.Anchor; var font = Text.Font; var color = GUI.color;
  try { __instance.optionalTitle = null; Frame(__instance); LogConsole.Draw(inRect); return false; }
  catch (Exception e) {
   // An "ExitGUIException" is Unity's own way out of a frame, not a failure.
   if (e is ExitGUIException) throw;
   failed = true;
   __instance.optionalTitle = "Debug log";
   Log.Warning("[Mod Window Redux] The console could not be drawn, the game's own is used: " + e);
   return true;
  } finally { Text.Anchor = anchor; Text.Font = font; GUI.color = color; }
 }
}

/// <summary>The game forgets at every launch that the player switched off opening the console on an error; the mod keeps it.</summary>
internal static class LogAutoOpen {
 static readonly FieldInfo? can = AccessTools.Field(typeof(EditWindow_Log), "canAutoOpen");
 static readonly FieldInfo? wants = AccessTools.Field(typeof(EditWindow_Log), "wantsToOpen");

 internal static bool On => can?.GetValue(null) is not false;

 /// <summary>At the mod's start, before the game's definitions load: an error already logged does not open the console either.</summary>
 internal static void Apply() {
  if (Config.Current.consoleAutoOpen) return;
  can?.SetValue(null, false);
  wants?.SetValue(null, false);
 }

 internal static void Save() {
  Config.Current.consoleAutoOpen = On;
  Config.Current.Mod?.WriteSettings();
 }
}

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

 internal static readonly string[] Themes = { "Classic", "Redux" };
 internal static bool GameTheme => Config.Current.consoleTheme == 0;
 // RimWorld's tiny font breaks up at an interface scale below 1: the mod's style writes in the small one.
 const GameFont Fine = GameFont.Small;
 // Buttons of the mod's style are taller and lettered larger than the game's.
 static float H => GameTheme ? 32f : 36f;
 const int ButtonFont = 17;
 static float ButtonTextWidth(string label) {
  var font = Text.Font;
  Text.Font = GameFont.Small;
  var style = Text.CurFontStyle; int size = style.fontSize;
  if (!GameTheme) style.fontSize = ButtonFont;
  float width = Text.CalcSize(label).x;
  style.fontSize = size; Text.Font = font;
  return width;
 }
 static Color Ink => GameTheme ? Color.white : ModTheme.Text;
 static Color Accent => GameTheme ? Ui.Accent : ModTheme.Amber;
 static Color Subtle => GameTheme ? Ui.Subtle : ModTheme.Muted;

 /// <summary>A filled mark: square as in the game, rounded in the mod's theme.</summary>
 static void Box(Rect r, Color color) { if (GameTheme) Widgets.DrawBoxSolid(r, color); else ModTheme.Rounded(r, color, 5f); }

 /// <summary>The ground of a part of the window: a plain framed card, or a panel of the mod window.</summary>
 static void Card(Rect r, Color color) { if (GameTheme) Ui.Panel(r); else ModTheme.Rounded(r, color, 8f); }

 static LogMessage? jumpTo;
 static bool atEnd = true, toEnd;
 static string search = "";
 static bool dragging;
 static float viewHeight, heightsWidth;
 static int lastCount;
 static LogMessage? lastNewest;
 static readonly Dictionary<LogMessage, float> heights = new Dictionary<LogMessage, float>();

 static Color ColorOf(LogMessageType type) => type == LogMessageType.Error ? ErrorColor : type == LogMessageType.Warning ? WarnColor : InfoColor;

 internal static void Draw(Rect rect) {
  var all = Log.Messages.ToList();
  int infos = 0, warns = 0, errors = 0;
  foreach (var m in all) if (m.type == LogMessageType.Error) errors++; else if (m.type == LogMessageType.Warning) warns++; else infos++;

  Header(new Rect(rect.x, rect.y, rect.width - 34f, 34f));
  rect.yMin += 44f;

  // One line: what is shown, the search, and the two things done most; the rest is under "More".
  float x = rect.x, y = rect.y;
  if (Filter(ref x, y, T("Log.Info"), infos, showMessages(), InfoColor)) showMessages() = !showMessages();
  if (Filter(ref x, y, T("Log.Warnings"), warns, showWarnings(), WarnColor)) showWarnings() = !showWarnings();
  if (Filter(ref x, y, T("Log.Errors"), errors, showErrors(), ErrorColor)) showErrors() = !showErrors();
  float right = rect.xMax;
  if (RightButton(ref right, y, T("Log.More"))) More(all);
  if (RightButton(ref right, y, T("Log.CopyAll"))) CopyAll(all);
  if (RightButton(ref right, y, T("Log.Clear"))) { Log.Clear(); clearAll?.Invoke(null, null); heights.Clear(); }
  var box = new Rect(x + 6f, y, Mathf.Max(80f, right - x - 12f - (search.Length > 0 ? H : 0f)), H);
  Text.Font = GameFont.Small;
  search = SearchField(box, search);
  if (search.Length == 0) {
   GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
   Widgets.Label(new Rect(box.x + 8f, box.y, box.width - 8f, box.height), T("Log.Search"));
   Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  } else if (Link(new Rect(box.xMax + 2f, y, H - 4f, H), "×", Subtle)) { search = ""; GUI.FocusControl(null); }
  y += H + 8f;

  var error = errors > 0 ? all.LastOrDefault(m => m.type == LogMessageType.Error) : null;
  var shown = all.Where(Visible).ToList();
  var sel = selected();
  if (sel != null && !shown.Contains(sel)) selected() = sel = null;
  if (openDetails) {
   openDetails = false;
   if (sel == null && shown.Count > 0) { selected() = sel = shown[shown.Count - 1]; detailScroll() = Vector2.zero; }
  }

  const float footHeight = 28f;
  var body = new Rect(rect.x, y, rect.width, rect.yMax - y - footHeight - 4f);
  Footer(new Rect(rect.x + 2f, rect.yMax - footHeight, rect.width - 26f, footHeight), shown.Count, all.Count, error);
  Text.Font = GameFont.Small;
  float details = sel == null ? 0f : Mathf.Clamp(detailHeight(), 60f, Mathf.Max(60f, body.height - 80f));
  Listing(new Rect(body.x, body.y, body.width, body.height - details - (sel == null ? 0f : 8f)), shown);
  if (sel != null) Details(new Rect(body.x, body.yMax - details, body.width, details), sel, body);
 }

 static bool openDetails;

 /// <summary>Under the list: how much is shown and the way to the newest error and to the end; auto-open at the right.</summary>
 static void Footer(Rect r, int shown, int total, LogMessage? error) {
  float x = r.x;
  Text.Font = Fine;
  string count = T("Log.Shown", shown.ToString(), total.ToString());
  float cw = Text.CalcSize(count).x + 4f;
  GUI.color = Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(x, r.y, cw, r.height), count);
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  x += cw + 16f;
  if (error != null) {
   string label = T("Log.ToError");
   float w = Text.CalcSize(label).x + 8f;
   var link = new Rect(x, r.y, w, r.height);
   if (Mouse.IsOver(link)) TooltipHandler.TipRegion(link, (error.text ?? "").Split('\n')[0].Truncate(900f));
   if (Link(link, label, Color.Lerp(ErrorColor, Color.white, 0.2f))) {
    showErrors() = true; search = "";
    selected() = error; detailScroll() = Vector2.zero; jumpTo = error;
   }
   x += w + 16f;
  }
  if (!atEnd) {
   Text.Font = Fine;
   string label = T("Log.ToEnd");
   if (Link(new Rect(x, r.y, Text.CalcSize(label).x + 8f, r.height), label, Accent)) toEnd = true;
  }
  Text.Font = Fine;
  string auto = T("Log.AutoOpen");
  float aw = Text.CalcSize(auto).x + 28f;
  if (Check(new Rect(r.xMax - aw, r.y, aw, r.height), auto, autoOpen())) autoOpen() = !autoOpen();
  Text.Font = GameFont.Small;
 }

 /// <summary>A small box with a tick and its name: a setting, not a button.</summary>
 static bool Check(Rect r, string label, bool on) {
  bool over = Mouse.IsOver(r);
  var box = new Rect(r.x, r.center.y - 8f, 16f, 16f);
  if (on) Widgets.DrawBoxSolid(box.ContractedBy(4f), Accent);
  GUI.color = on ? Accent : new Color(1f, 1f, 1f, over ? 0.6f : 0.35f);
  Widgets.DrawBox(box);
  GUI.color = over ? Ink : Subtle; Text.Font = Fine; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(box.xMax + 8f, r.y, r.width - 24f, r.height), label);
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  return Widgets.ButtonInvisible(r);
 }

 /// <summary>Words that are pressed: no frame.</summary>
 static bool Link(Rect r, string label, Color color) {
  GUI.color = Mouse.IsOver(r) ? Color.Lerp(color, Color.white, 0.4f) : color;
  Text.Font = Fine; Text.Anchor = TextAnchor.MiddleCenter;
  Widgets.Label(r, label);
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  return Widgets.ButtonInvisible(r);
 }

 /// <summary>A kind of message shown or not: a dot of its colour and the count; a quiet ground while it is shown.</summary>
 static bool Filter(ref float x, float y, string name, int count, bool on, Color color) {
  Text.Font = GameFont.Small;
  string label = name + "  " + count;
  var r = new Rect(x, y, Text.CalcSize(label).x + 34f, H);
  x += r.width + 4f;
  bool over = Mouse.IsOver(r);
  if (on || over) Box(r, new Color(1f, 1f, 1f, on ? over ? 0.11f : 0.07f : 0.04f));
  Box(new Rect(r.x + 10f, r.center.y - 4f, 8f, 8f), on ? color : new Color(color.r, color.g, color.b, 0.25f));
  GUI.color = on ? Ink : Subtle; Text.Anchor = TextAnchor.MiddleLeft;
  Widgets.Label(new Rect(r.x + 26f, r.y, r.width - 26f, r.height), label);
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white;
  return Widgets.ButtonInvisible(r);
 }

 static bool RightButton(ref float right, float y, string label) {
  float w = ButtonTextWidth(label) + (GameTheme ? 22f : 28f);
  right -= w;
  float x = right;
  right -= 4f;
  return Chip(ref x, y, label, false, Accent, w, action: true);
 }

 /// <summary>What is pressed now and then.</summary>
 static void More(List<LogMessage> all) {
  var options = new List<FloatMenuOption> {
   new FloatMenuOption(Mark(DebugSettings.pauseOnError) + T("Log.PauseOnError"), () => DebugSettings.pauseOnError = !DebugSettings.pauseOnError),
  };
  // A size opens the details pane, of the newest line shown if none is picked.
  foreach (var (name, size) in new[] { ("S", 100f), ("M", 300f), ("L", 700f) }) {
   float chosen = size;
   options.Add(new FloatMenuOption(Mark(selected() != null && Mathf.Abs(detailHeight() - size) < 1f) + T("Log.Trace") + " " + name,
    () => { detailHeight() = chosen; openDetails = true; }));
  }
  if (selected() != null) options.Add(new FloatMenuOption(T("Log.CloseDetails"), () => selected() = null));
  Find.WindowStack.Add(new FloatMenu(options));
 }

 static bool Visible(LogMessage m) {
  if (m.type == LogMessageType.Error ? !showErrors() : m.type == LogMessageType.Warning ? !showWarnings() : !showMessages()) return false;
  return search.Length == 0 || (m.text ?? "").IndexOf(search, StringComparison.OrdinalIgnoreCase) >= 0;
 }

 /// <summary>A button: lit in its colour when on. Moves <paramref name="x"/> past it.</summary>
 static bool Chip(ref float x, float y, string label, bool on, Color color, float width = 0f, bool action = false) {
  Text.Font = GameFont.Small;
  if (width <= 0f) width = ButtonTextWidth(label) + (GameTheme ? 22f : 30f);
  var r = new Rect(x, y, width, H);
  x += width + 4f;
  bool over = Mouse.IsOver(r), pressed;
  if (GameTheme) {
   // The game's buttons: lit while switched on.
   pressed = ModTheme.ClassicButton(r, label, on);
  } else {
   var style = Text.CurFontStyle; int size = style.fontSize;
   style.fontSize = ButtonFont;
   pressed = ThemeButton(r, label, on);
   style.fontSize = size;
  }
  Text.Font = GameFont.Small;
  return pressed;
 }

 /// <summary>The flat rounded button of the mod's style.</summary>
 static bool ThemeButton(Rect r, string label, bool on) {
  bool over = Mouse.IsOver(r);
  ModTheme.Rounded(r, on ? over ? Color.Lerp(ModTheme.Amber, Color.white, 0.15f) : ModTheme.Amber : over ? ModTheme.Hover : ModTheme.Card, 5f);
  Text.Font = GameFont.Small;
  if (Text.CalcSize(label).x > r.width - 6f) Text.Font = GameFont.Tiny;
  bool wrap = Text.WordWrap;
  Text.Anchor = TextAnchor.MiddleCenter; Text.WordWrap = false;
  GUI.color = on ? ModTheme.OnAmber : ModTheme.Text;
  Widgets.Label(r, label);
  GUI.color = Color.white; Text.WordWrap = wrap; Text.Anchor = TextAnchor.UpperLeft; Text.Font = GameFont.Small;
  if (!Widgets.ButtonInvisible(r)) return false;
  Click();
  return true;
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

 /// <summary>Who wrote the line: its name in its colour, the game's own dim.</summary>
 static void Source(Rect r, string source) {
  bool ours = source == "Mod Window Redux";
  Text.Font = Fine;
  GUI.color = ours ? Accent : source == "RimWorld" ? Subtle : InfoColor;
  Widgets.Label(r, source.Truncate(r.width));
  GUI.color = Color.white;
  if (Mouse.IsOver(r)) TooltipHandler.TipRegion(r, source);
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
   if (ModFrame.Bracket(new Rect(band.xMax - 40f, band.y + 6f, 30f, 30f))) Find.WindowStack.TryRemove(typeof(EditWindow_Log));
  }
  Text.Font = GameFont.Medium; Text.Anchor = TextAnchor.MiddleLeft;
  string title = T("Log.Title");
  float tw = Text.CalcSize(title).x;
  Widgets.Label(new Rect(r.x + 10f, r.y, tw + 4f, r.height), title);
  Text.Font = Fine; GUI.color = Subtle;
  Widgets.Label(new Rect(r.x + 26f + tw, r.y + 1f, Mathf.Max(0f, r.width - 26f - tw), r.height), "RimWorld " + RimWorld.VersionControl.CurrentVersionStringWithRev + " · " + T("Log.Mods", LoadedModManager.RunningModsListForReading.Count.ToString()));
  Text.Anchor = TextAnchor.UpperLeft; GUI.color = Color.white; Text.Font = GameFont.Small;
  if (GameTheme) Widgets.DrawBoxSolid(new Rect(r.x, r.yMax + 4f, r.width + 34f, 1f), new Color(1f, 1f, 1f, 0.2f));
 }

 static void Listing(Rect r, List<LogMessage> shown) {
  Card(r, ModTheme.Panel);
  var frame = r;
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
   if (isSelected && GameTheme) Widgets.DrawHighlightSelected(row);
   else if (isSelected) Widgets.DrawBoxSolid(row, new Color(Accent.r, Accent.g, Accent.b, 0.20f));
   else if (m.type == LogMessageType.Error) Widgets.DrawBoxSolid(row, new Color(kind.r, kind.g, kind.b, 0.10f));
   else if (m.type == LogMessageType.Warning) Widgets.DrawBoxSolid(row, new Color(kind.r, kind.g, kind.b, 0.06f));
   Widgets.DrawBoxSolid(new Rect(row.x + 10f, row.yMax - 1f, row.width - 20f, 1f), new Color(1f, 1f, 1f, 0.045f));
   if (Mouse.IsOver(row)) Widgets.DrawBoxSolid(row, new Color(1f, 1f, 1f, 0.05f));
   // A stripe only where something is wrong.
   if (m.type != LogMessageType.Message) Widgets.DrawBoxSolid(new Rect(row.x + 3f, row.y + 6f, 3f, row.height - 12f), kind);
   Text.Font = Fine;
   GUI.color = Subtle;
   Widgets.Label(new Rect(12f, row.y + 6f, TimeW, 20f), TimeOf(m));
   GUI.color = m.type == LogMessageType.Message ? Ink : Color.Lerp(kind, Color.white, 0.25f);
   Widgets.Label(new Rect(TextLeft, row.y + 6f, textWidth, row.height - 8f), Marked(Body(m, out string source)));
   Source(new Rect(SourceLeft, row.y + 6f, SourceW, 20f), source);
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
