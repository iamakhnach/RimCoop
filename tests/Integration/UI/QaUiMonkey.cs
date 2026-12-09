#if RIMCOOP_QA
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopqamonkey (qa/run.sh --monkey): the guest presses EVERY button the game draws, one at a time, in a
/// set of UI states (every main tab, the world map, every selectable thing kind with every inspect tab,
/// the mod's windows), then every gizmo of every selected thing and every entry of every float menu a press
/// opened. Host and guest keep comparing digests the whole time, so a press that changes the guest's game
/// differently from the host's ends in a resync, which is logged with the presses that came just before it.
/// A button press is forced: Widgets.ButtonText/ButtonImage/ButtonInvisible return true (checkboxes flip)
/// for the one button that is armed, in the next repaint. Buttons whose label means leaving the game are skipped.
/// -rimcoopqamonkeyonly=a,b runs only the states with these names (see "[RimCoop QA MONKEY] states:").
/// </summary>
static class QaUiMonkey {
 internal static bool Enabled => GenCommandLine.CommandLineArgPassed("rimcoopqamonkey");
 static readonly Regex Skip = new Regex("quit|exit|выйти|выход|главное меню|main menu|abandon|покинуть|leave|disconnect|отключ|остановить сессию|stop session|сдаться|"
  // The links of the game menu (ListableOption_WebLink): the game's site, blog, subreddit, wiki, the author's page and book, translation help, soundtrack.
  + "о вселенной|about rimworld|ludeon|реддит|reddit|вики|wiki|тайнен|tynan|помощь в переводе|translat|саундтрек|soundtrack", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
 static readonly string[] BaseWindows = { "CoopPauseWindow", "Window_CoopLoading" };

 // ---- hooks -------------------------------------------------------------------------------------
 static string scope = "root";
 static Dictionary<string, List<string>> frame = new Dictionary<string, List<string>>();
 static Dictionary<string, List<string>> lastFrame = new Dictionary<string, List<string>>();
 static string armScope = "";
 static int armIndex = -1;
 static bool fired;
 static string firedLabel = "";
 static bool installed;
 static IDisposable? held;
 static int errors;
 static readonly List<string> errorTexts = new List<string>();
 static readonly List<(float at, string what)> recent = new List<(float, string)>();

 static void Install() {
  if (installed) return;
  installed = true;
  var h = new Harmony("rimcoop.qa.monkey");
  var post = new HarmonyMethod(typeof(QaUiMonkey), nameof(PostButton));
  var postCheck = new HarmonyMethod(typeof(QaUiMonkey), nameof(PostCheckbox));
  int n = 0;
  foreach (var m in typeof(Widgets).GetMethods(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static)) {
   try {
    if (m.ReturnType == typeof(bool) && (m.Name == "ButtonText" || m.Name == "ButtonImage" || m.Name == "ButtonImageWithBG" || m.Name == "ButtonInvisible" || m.Name == "ButtonTextSubtle" || m.Name == "ButtonImageFitted")) { h.Patch(m, postfix: post); n++; }
    else if (m.ReturnType == typeof(void) && (m.Name == "CheckboxLabeled" || m.Name == "Checkbox") && m.GetParameters().Any(p => p.Name == "checkOn" && p.ParameterType.IsByRef)) { h.Patch(m, postfix: postCheck); n++; }
   } catch (Exception e) { Log.Warning("[RimCoop QA MONKEY] cannot patch " + m.Name + ": " + e.Message); }
  }
  var inner = AccessTools.Method(typeof(Window), "InnerWindowOnGUI");
  if (inner != null) h.Patch(inner, prefix: new HarmonyMethod(typeof(QaUiMonkey), nameof(PreWindow)), postfix: new HarmonyMethod(typeof(QaUiMonkey), nameof(PostWindow)));
  Application.logMessageReceived += (text, stack, type) => {
   if (type != LogType.Error && type != LogType.Exception) return;
   if (text.StartsWith("[RimCoop QA", StringComparison.Ordinal)) return;
   // Printed by the game whenever something asks the player's faction for its relation with itself; not tied to a press.
   if (text.IndexOf("has null relation with", StringComparison.Ordinal) >= 0) { Log.Message("[RimCoop QA MONKEY] ignored known message: " + text); return; }
   errors++;
   if (errorTexts.Count < 6) errorTexts.Add(text.Length > 160 ? text.Substring(0, 160) : text);
  };
  Log.Message("[RimCoop QA MONKEY] patched " + n + " widget methods");
 }

 static void PreWindow(Window __instance) { scope = __instance.GetType().Name; }
 static void PostWindow() { scope = "root"; }

 static string Key(object[] args) {
  string label = args.OfType<string>().FirstOrDefault() ?? "";
  var r = args.OfType<Rect>().FirstOrDefault();
  return label + "@" + Mathf.RoundToInt(r.x) + "," + Mathf.RoundToInt(r.y) + "," + Mathf.RoundToInt(r.width) + "," + Mathf.RoundToInt(r.height);
 }

 /// <summary>Counts the button in its scope and, when it is the armed one, makes it report a press.</summary>
 static bool Count(object[] args) {
  var e = Event.current;
  if (e == null || e.type != EventType.Repaint) return false;
  if (!frame.TryGetValue(scope, out var list)) frame[scope] = list = new List<string>();
  int i = list.Count;
  list.Add(Key(args));
  if (fired || armIndex != i || armScope != scope) return false;
  fired = true;
  string label = args.OfType<string>().FirstOrDefault() ?? "";
  firedLabel = list[i];
  if (Skip.IsMatch(label)) { firedLabel = "SKIPPED " + list[i]; return false; }
  // The mod captures only input of a mouse or key event; a forced press in a repaint must count as the player's.
  held ??= new NativeInputEvent.SimulatedInput();
  return true;
 }

 static void PostButton(object[] __args, ref bool __result) { if (Count(__args)) __result = true; }
 static void PostCheckbox(object[] __args, ref bool checkOn) { if (Count(__args)) checkOn = !checkOn; }

 // ---- the driver --------------------------------------------------------------------------------
 sealed class UiState {
  public string Name = "";
  public Action Setup = () => { };
  public Thing? Thing;
  public bool Gizmos;
 }

 static IEnumerator? routine;
 static int waitFrames;
 static Action<string, bool, string>? report;
 static readonly HashSet<string> clicked = new HashSet<string>();
 static int pressed, skipped, missed, gizmosPressed, menuEntries;
 static readonly Dictionary<string, List<string>> problems = new Dictionary<string, List<string>>();
 static int lastResyncs;

 internal static bool Step(float now, Action<string, bool, string> check) {
  if (!Session.QaGuestReady || Current.Game == null || Current.ProgramState != ProgramState.Playing) return false;
  report = check;
  held?.Dispose(); held = null;
  if (routine == null) { Install(); routine = Run(); lastResyncs = Session.QaResyncs; }
  // Hold while the game is being synchronised.
  if (Session.HostBusy) return false;
  if (Session.QaResyncs != lastResyncs) {
   lastResyncs = Session.QaResyncs;
   string cause = string.Join(" <- ", recent.AsEnumerable().Reverse().Where(r => now - r.at < 8f).Take(6).Select(r => r.what));
   Problem(currentState, "RESYNC after: " + (cause.Length == 0 ? "(nothing in the last 8 s)" : cause));
  }
  if (waitFrames > 0) { waitFrames--; return false; }
  lastFrame = frame; frame = new Dictionary<string, List<string>>();
  try {
   if (!routine.MoveNext()) return true;
   if (routine.Current is int w) waitFrames = w;
  } catch (Exception e) {
   Problem(currentState, "monkey crashed: " + e);
   return true;
  }
  return false;
 }

 static string currentState = "-";
 static void Problem(string state, string text) {
  if (!problems.TryGetValue(state, out var l)) problems[state] = l = new List<string>();
  l.Add(text);
  Log.Warning("[RimCoop QA MONKEY] " + state + " problem: " + text);
 }
 static void Note(string what) { recent.Add((Time.realtimeSinceStartup, what)); if (recent.Count > 30) recent.RemoveAt(0); Log.Message("[RimCoop QA MONKEY] " + what); }

 static bool Base(Window w) => BaseWindows.Contains(w.GetType().Name);

 static void Cleanup() {
  try { Find.Targeter.StopTargeting(); } catch { }
  foreach (var w in Find.WindowStack.Windows.ToList()) if (!Base(w)) w.Close(false);
  try { Find.MainTabsRoot.EscapeCurrentTab(false); } catch { }
  try { Find.Selector.ClearSelection(); } catch { }
  try { if (WorldRendererUtility.WorldRendered) Find.World.renderer.wantedMode = WorldRenderMode.None; } catch { }
  try { Find.CameraDriver.config.dollyRateKeys = Find.CameraDriver.config.dollyRateKeys; } catch { }
 }

 static IEnumerable<UiState> States() {
  var map = Find.AnyPlayerHomeMap ?? Find.CurrentMap;
  yield return new UiState { Name = "base", Setup = () => { } };
  foreach (var def in DefDatabase<MainButtonDef>.AllDefs.Where(d => d.tabWindowClass != null).OrderBy(d => d.defName)) {
   var d = def;
   yield return new UiState { Name = "tab-" + d.defName, Setup = () => Find.MainTabsRoot.SetCurrentTab(d, false) };
  }
  yield return new UiState { Name = "world", Setup = () => { if (Find.World != null) Find.World.renderer.wantedMode = WorldRenderMode.Planet; } };
  var modWindows = new (string, Func<Window>)[] {
   ("win-CoopMenu", () => new CoopMenuWindow()), ("win-CoopMenuJoin", () => new CoopMenuWindow(join: true)), ("win-Chat", () => new Dialog_CoopChat()),
   ("win-Decisions", () => new CoopDecisionsWindow()), ("win-DevTools", () => new DevToolsWindow()),
  };
  foreach (var (name, make) in modWindows) { var mk = make; yield return new UiState { Name = name, Setup = () => Find.WindowStack.Add(mk()) }; }
  // One thing of every kind the colony owns; every inspect tab type once (the colonist gets all of its own).
  var seenTabs = new HashSet<Type>();
  var things = map.listerThings.AllThings.Where(t => t.Spawned && t.Faction == Faction.OfPlayer && (t is Pawn || t.def.category == ThingCategory.Building)).ToList();
  var seenDefs = new HashSet<string>();
  foreach (var t in things.OrderBy(t => t.thingIDNumber)) {
   string kind = t is Pawn p ? "pawn-" + (p.RaceProps.Humanlike ? "human" : p.def.defName) + (p.Drafted ? "" : "") : t.def.defName;
   if (!seenDefs.Add(kind)) continue;
   var thing = t;
   var tabs = t.GetInspectTabs()?.Where(tab => tab != null).ToList() ?? new List<InspectTabBase>();
   var tabTypes = tabs.Select(tab => tab.GetType()).Where(ty => kind == "pawn-human" || seenTabs.Add(ty)).ToList();
   yield return new UiState { Name = "sel-" + kind, Thing = thing, Gizmos = true, Setup = () => { Find.Selector.ClearSelection(); Find.Selector.Select(thing, false, false); } };
   foreach (var ty in tabTypes) {
    var tt = ty;
    yield return new UiState { Name = "sel-" + kind + "-tab-" + tt.Name, Thing = thing, Setup = () => { Find.Selector.ClearSelection(); Find.Selector.Select(thing, false, false); InspectPaneUtility.OpenTab(tt); } };
   }
  }
 }

 static IEnumerator Run() {
  yield return 30;
  string only = "";
  foreach (var a in Environment.GetCommandLineArgs()) if (a.StartsWith("-rimcoopqamonkeyonly=", StringComparison.Ordinal)) only = a.Substring(21);
  var wanted = only.Length == 0 ? null : new HashSet<string>(only.Split(','));
  Cleanup();
  var states = States().Where(s => wanted == null || wanted.Contains(s.Name)).ToList();
  Log.Message("[RimCoop QA MONKEY] states: " + string.Join(",", states.Select(s => s.Name)));
  foreach (var state in states) {
   currentState = state.Name;
   int pressedAtStart = pressed, errorsAtStart = errors, missedAtStart = missed;
   Cleanup(); yield return 4;
   try { state.Setup(); } catch (Exception e) { Problem(state.Name, "setup failed: " + e.Message); }
   yield return 8;
   var targets = new List<(string scope, int index, string key)>();
   foreach (var kv in lastFrame) for (int i = 0; i < kv.Value.Count; i++) targets.Add((kv.Key, i, kv.Key + "|" + kv.Value[i]));
   foreach (var tg in targets) {
    // A button already pressed in an earlier state (the bottom bar, the time controls) is not pressed again.
    if (state.Name != "base" && tg.scope == "root" && clicked.Contains(tg.key)) continue;
    if (!clicked.Add(tg.key)) continue;
    Cleanup(); yield return 3;
    try { state.Setup(); } catch { }
    yield return 5;
    armScope = tg.scope; armIndex = tg.index; fired = false; firedLabel = "";
    int wait = 0;
    while (!fired && wait++ < 6) yield return 1;
    armIndex = -1;
    if (!fired) { missed++; continue; }
    if (firedLabel.StartsWith("SKIPPED", StringComparison.Ordinal)) { skipped++; Note(state.Name + " " + tg.scope + "#" + tg.index + " " + firedLabel); continue; }
    pressed++;
    Note(state.Name + " " + tg.scope + "#" + tg.index + " " + firedLabel);
    Log.ResetMessageCount();
    yield return 8;
    // A press that opened a float menu: choose every entry.
    for (int round = 0; round < 2; round++) {
     var menus = Find.WindowStack.Windows.OfType<FloatMenu>().ToList();
     if (menus.Count == 0) break;
     foreach (var menu in menus) {
      var options = (List<FloatMenuOption>?)AccessTools.Field(typeof(FloatMenu), "options")?.GetValue(menu) ?? new List<FloatMenuOption>();
      for (int k = 0; k < options.Count; k++) {
       var opt = options[k];
       if (opt.Disabled || Skip.IsMatch(opt.Label ?? "")) continue;
       menuEntries++;
       Note(state.Name + " menu entry '" + opt.Label + "' of " + tg.scope + "#" + tg.index);
       try { using (new NativeInputEvent.SimulatedInput()) opt.Chosen(false, menu); } catch (Exception e) { Problem(state.Name, "menu entry '" + opt.Label + "': " + e.GetType().Name + " " + e.Message); }
       yield return 10;
       try { Find.Targeter.StopTargeting(); } catch { }
       foreach (var w in Find.WindowStack.Windows.ToList()) if (!Base(w) && !(w is FloatMenu)) w.Close(false);
       // The menu may be gone after a choice: reopen the same state and press again to reach the next entry.
       if (k + 1 < options.Count) {
        Cleanup(); yield return 3;
        try { state.Setup(); } catch { }
        yield return 5;
        armScope = tg.scope; armIndex = tg.index; fired = false;
        int again = 0;
        while (!fired && again++ < 6) yield return 1;
        armIndex = -1;
        yield return 8;
        menu.Close(false);
        var reopened = Find.WindowStack.Windows.OfType<FloatMenu>().FirstOrDefault();
        if (reopened == null) break;
        options = (List<FloatMenuOption>?)AccessTools.Field(typeof(FloatMenu), "options")?.GetValue(reopened) ?? new List<FloatMenuOption>();
       }
      }
     }
     break;
    }
    if (errors > errorsAtStart) { Problem(state.Name, tg.scope + "#" + tg.index + " " + firedLabel + ": " + (errors - errorsAtStart) + " error(s): " + string.Join(" | ", errorTexts.Take(2))); errorsAtStart = errors; errorTexts.Clear(); }
    yield return 4;
   }
   // Every gizmo of the selected thing: the command bar's own buttons.
   if (state.Gizmos && state.Thing != null) {
    int gizmoCount = 0;
    try { Cleanup(); state.Setup(); gizmoCount = state.Thing.GetGizmos().Count(); } catch (Exception e) { Problem(state.Name, "gizmos: " + e.Message); }
    for (int g = 0; g < gizmoCount; g++) {
     Cleanup(); yield return 3;
     Gizmo? gizmo = null;
     try { state.Setup(); gizmo = state.Thing.GetGizmos().ElementAtOrDefault(g); } catch (Exception e) { Problem(state.Name, "gizmo " + g + ": " + e.Message); }
     yield return 4;
     if (gizmo is Command cmd && !cmd.Disabled) {
      string label = cmd.defaultLabel ?? cmd.GetType().Name;
      if (Skip.IsMatch(label)) { skipped++; continue; }
      gizmosPressed++;
      Note(state.Name + " gizmo#" + g + " " + cmd.GetType().Name + " '" + label + "'");
      Log.ResetMessageCount();
      int before = errors;
      try { using (new NativeInputEvent.SimulatedInput()) cmd.ProcessInput(new Event()); } catch (Exception e) { Problem(state.Name, "gizmo '" + label + "': " + e.GetType().Name + " " + e.Message); }
      yield return 10;
      if (errors > before) { Problem(state.Name, "gizmo '" + label + "': " + (errors - before) + " error(s): " + string.Join(" | ", errorTexts.Take(2))); errorTexts.Clear(); }
      var menu = Find.WindowStack.Windows.OfType<FloatMenu>().FirstOrDefault();
      if (menu != null) {
       var options = (List<FloatMenuOption>?)AccessTools.Field(typeof(FloatMenu), "options")?.GetValue(menu) ?? new List<FloatMenuOption>();
       var first = options.FirstOrDefault(o => !o.Disabled && !Skip.IsMatch(o.Label ?? ""));
       if (first != null) { menuEntries++; Note(state.Name + " gizmo menu entry '" + first.Label + "'"); try { using (new NativeInputEvent.SimulatedInput()) first.Chosen(false, menu); } catch (Exception e) { Problem(state.Name, "gizmo menu '" + first.Label + "': " + e.Message); } yield return 10; }
      }
     }
    }
   }
   Cleanup(); yield return 4;
   int pressedHere = pressed - pressedAtStart;
   yield return 60; // let the digest check of the last presses arrive before judging the state
   problems.TryGetValue(state.Name, out var list);
   report!("ui-monkey-" + state.Name, list == null || list.Count == 0, pressedHere + " pressed, " + (missed - missedAtStart) + " not reachable" + (list == null ? "" : ": " + string.Join(" | ", list.Take(3))));
  }
  Cleanup();
  Log.Message("[RimCoop QA MONKEY] done: " + pressed + " buttons pressed, " + gizmosPressed + " gizmos, " + menuEntries + " float menu entries, " + skipped + " skipped on purpose, " + missed + " not reachable");
  yield return 40;
  // Buttons are pressed during a repaint, so a hidden window presses nothing: that is not a pass.
  bool hidden = pressed == 0 && !QaPatchCoverage.WindowRendering;
  report!("ui-monkey", problems.Count == 0 && !hidden, pressed + " buttons, " + gizmosPressed + " gizmos, " + menuEntries + " menu entries, " + problems.Count + " state(s) with problems" + (hidden ? "; the guest window is not repainting (keep it visible), no button was pressed" : ""));
 }
}
}
#endif
