using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LudeonTK;
using RimCoop.Core;
using RimWorld;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// The game's own cheat actions in co-op. An action is named by its place in the game's debug tree and run by
/// every player at the same tick, with the sender's map, cell and pawn standing in for the mouse, the current map
/// and the selection. When an action then asks for more (a list of choices, a click, a rectangle), only the
/// sender is asked, and the command is sent again with the answer; every player replays the same steps.
/// Windows of other kinds cannot be shared and are reported; actions that only inspect, draw or write files are
/// not offered.
/// </summary>
internal static partial class DevTools {
 static readonly string[] Unshared = { "flash", "dump", "visualizer", "debugger", "atlas", "reload", "unload", "effecter", "animation", "camera", "lesson", "output", "benchmark", "test", "log ", "copy", "export",
  "measure", "profiler", "logging", "logjob", "logmap", "log generated", "leak", "display", "view render", "comparelineofsight", "checkreachability", "draw " };
 // The window's own pages do these already (spawning with a count and a faction, effects, tools, minds, research).
 static readonly HashSet<string> OwnTools = new HashSet<string>(StringComparer.Ordinal) {
  "spawnthing", "spawnfullthingstack", "spawnstackof25", "spawnstackof75", "tryplacedirectthing", "tryplacedirectfullstack",
  "tryplacedirectstackof25", "spawnpawn", "explosion", "lightningstrike", "addgas", "finishallresearch", "changeweather",
  "destroy", "kill", "teleport", "resurrect", "tendbleedinghediffs", "destroyfire", "growplanttomaturity", "mentalstate", "inspiration", "doincident",
 };
 // These end in a game window that is not shared: "add techprint" then does nothing, and the styling and caravan
 // windows would open for every player and change only that player's game.
 static readonly HashSet<string> Broken = new HashSet<string>(StringComparer.Ordinal) { "addtechprinttoproject", "changestyle", "forcereformincurrentmap" };
 // These failed in the sweep of every cheat on two copies (s-dev-cheats): an error from the game's own code, or an
 // end that cannot be shared. Each is a name or the end of a path in the cheat tree.
 static readonly string[] Failing = {
  "activatehediffgiver", "addinfectionpathway", "visitorgift", "donextgenstep", "generatepocketmap", "applytechprintonproject",
  "removemutatorfromcurrentmaptile", "basegen/ship_populate", "sketchgen/monument/1", "usegenstep/genstep_randomselector",
  "usescatterer/verse.genstep_scattergroup", "usescatterer/verse.genstep_scattergroupprefabs", "usescatterer/rimworld.genstep_scatterlayout",
  // With the expansions: the first generated different maps on two players, the second throws in the game's code.
  "regeneratemapwithlandmark", "spawnstatuecraftedby",
 };

 static bool Fails(DebugActionNode node) {
  var path = "/" + CheatNames.Normal(node.label);
  for (var up = node.parent; up != null; up = up.parent) path = "/" + CheatNames.Normal(up.label ?? "") + path;
  if (Failing.Any(end => path.EndsWith("/" + end, StringComparison.Ordinal))) return true;
  // Sand and incoming shuttles exist only with their expansions.
  if (!ModsConfig.OdysseyActive && (path.EndsWith("/addsand", StringComparison.Ordinal) || path.EndsWith("/removesand", StringComparison.Ordinal))) return true;
  if (ThingDefOf.ShuttleIncoming == null && path.EndsWith("/spawnshuttle/incoming", StringComparison.Ordinal)) return true;
  // The game cannot find a child's age for an animal.
  if (node.parent?.label != null && CheatNames.Normal(node.parent.label) == "spawnchild" &&
   DefDatabase<PawnKindDef>.GetNamedSilentFail(node.label) is { } kind && !kind.RaceProps.Humanlike) return true;
  // Filling an area works with things, not with creatures.
  return node.parent?.label != null && CheatNames.Normal(node.parent.label).StartsWith("spawnfillarea", StringComparison.Ordinal) &&
   DefDatabase<ThingDef>.GetNamedSilentFail(node.label)?.category == ThingCategory.Pawn;
 }
 internal static Vector3? CheatMouse;
 internal static CellRect? CheatRect;
 /// <summary>The action started the game's targeting cursor during a shared run: waiting for a point.</summary>
 internal static Action<LocalTargetInfo>? CheatAim;

 /// <summary>"rect": the action asks for a rectangle; "two": for a second click. Read from what its method does.</summary>
 static string? PointsOf(DebugActionNode node) {
  if (node.action == null) return null;
  foreach (var called in IlCalls.Of(node.action.Method)) {
   if (called.DeclaringType == typeof(DebugToolsGeneral) && called.Name == "GenericRectTool") return "rect";
   if (called.DeclaringType == typeof(DebugTool) && called.IsConstructor) return "two";
  }
  return null;
 }

 /// <summary>The action starts by showing a list: nothing happens until the sender picks from it.</summary>
 static bool OpensList(DebugActionNode node) =>
  node.action != null && IlCalls.Of(node.action.Method).Any(called => called.IsConstructor &&
   (called.DeclaringType == typeof(Dialog_DebugOptionListLister) || called.DeclaringType == typeof(FloatMenu)));

 /// <summary>The tree is built anew, so that every player reads the lists as they are at this moment.</summary>
 static DebugActionNode? ActionsRoot(bool fresh) {
  var root = AccessTools.Field(typeof(Dialog_Debug), "rootNode");
  var roots = AccessTools.Field(typeof(Dialog_Debug), "roots")?.GetValue(null) as System.Collections.IDictionary;
  if (root == null || roots == null) return null;
  if (fresh) { roots.Clear(); root.SetValue(null, null); }
  Dialog_Debug.TrySetupNodeGraph();
  foreach (System.Collections.DictionaryEntry pair in roots)
   if (pair.Key is Def def && def.defName == "Actions") return pair.Value as DebugActionNode;
  return null;
 }

 static DebugActionNode? Walk(DebugActionNode? node, IEnumerable<string> path) {
  foreach (var label in path) {
   if (node == null) return null;
   node.TrySetupChildren();
   // The game rewrites some labels after use (boss groups): a list opened before that still names the old one.
   node = node.children.FirstOrDefault(n => n.label == label) ?? node.children.FirstOrDefault(n => Unmarked(n.label) == Unmarked(label));
  }
  return node;
 }

 /// <summary>The game's mark of a boss group it would not allow now; the cheat calls it anyway.</summary>
 const string NotNow = " [NO]";

 static string Unmarked(string label) {
  if (label.EndsWith(NotNow, StringComparison.Ordinal)) label = label.Substring(0, label.Length - NotNow.Length);
  int called = label.IndexOf(" (times called:", StringComparison.Ordinal);
  return called < 0 ? label : label.Substring(0, called);
 }

 /// <summary>A building complex fails in the game's code when its rectangle has no room for enough rooms.</summary>
 const int ComplexSide = 40;

 internal static bool IsComplex(List<string> path) => path.Count > 0 && CheatNames.Normal(path[0]) == "spawncomplex";

 static void Warn(DevEntry entry, List<string> path, string label) {
  if (IsComplex(new List<string>(path) { label })) {
   entry.Warning = CoopUi.T("Dev.Warn.Complex", ComplexSide);
   entry.Note = entry.Warning;
  }
  if (path.Count == 0 || CheatNames.Normal(path[0]) != "spawnbossgroup" || !label.EndsWith(NotNow, StringComparison.Ordinal)) return;
  var boss = DefDatabase<BossgroupDef>.GetNamedSilentFail(Unmarked(label));
  var caller = PawnsFinder.AllMaps_FreeColonists.FirstOrDefault();
  string reason = boss != null && caller != null ? boss.Worker.CanResolve(caller).Reason ?? "" : "";
  entry.label = CheatNames.Of(Unmarked(label));
  entry.Note = CoopUi.T("Dev.Warn.BossNote");
  entry.Warning = CoopUi.T("Dev.Warn.Boss", reason);
 }

 // A co-op step covers an agreed range of ticks: a cheat that moves the clock would stop the whole session.
 static bool Shared(DebugActionNode node) =>
  !(Session.LockstepControllingClock && CheatNames.Normal(node.label) == "incrementtime") &&
  !Broken.Contains(CheatNames.Normal(node.label)) && !Fails(node) &&
  node.actionType != DebugActionType.ToolWorld && !Unshared.Any(word => node.label.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0);

 /// <summary>The actions at a place in the tree; at the top each knows its spot (outside the simulation: only reads).</summary>
 internal static List<DevEntry> GameEntries(List<string> path) {
  var list = new List<DevEntry>();
  try {
   var node = Walk(ActionsRoot(path.Count == 0), path);
   if (node == null) return list;
   node.TrySetupChildren();
   foreach (var child in node.children) {
    string spot = "";
    if (path.Count == 0) {
     if (OwnTools.Contains(CheatNames.Normal(child.label))) continue;
     spot = SpotOf(child.label, child.category);
     if (spot.Length == 0) continue;
    }
    if (!Shared(child) || !child.VisibleNow) continue;
    bool menu = child.childGetter != null || child.children.Count > 0;
    if (!menu && child.action == null && child.pawnAction == null) continue;
    string kind = menu ? "menu" : PointsOf(child) is { } points ? points : child.actionType == DebugActionType.ToolMapForPawns ? "pawn" : child.actionType == DebugActionType.ToolMap ? "cell" : OpensList(child) ? "list" : "run";
    var entry = Entry(kind, child.label, CheatNames.Of(child.LabelNow));
    entry.Game = true;
    entry.Spot = spot;
    // Inside a list the entries are just choices; at the top each says what it will ask for.
    entry.Note = path.Count == 0 || kind != "run" ? CoopUi.T("Dev.Note." + kind) : "";
    Warn(entry, path, child.label);
    list.Add(entry);
#if RIMCOOP_QA
    if (path.Count == 0 && !entry.label.Any(c => c >= 'а' && c <= 'я')) Log.Message("[RimCoop QA CHEATNAME] " + child.label);
#endif
   }
   if (path.Count == 0) list.Sort((x, y) => string.Compare(x.label, y.label, StringComparison.CurrentCultureIgnoreCase));
  } catch (Exception e) { Log.Warning("[RimCoop] Could not list the game's cheat actions: " + e); }
  return list;
 }

 /// <summary>What the sender gave with the command.</summary>
 internal const int NoPoint = 0, OnePoint = 1, TwoPoints = 2, Rectangle = 3;

 /// <summary>One shared run of a cheat: what to run, where, and the choices made so far.</summary>
 internal sealed class CheatRun {
  internal List<string> Path = new List<string>();
  internal List<(int index, string label)> Choices = new List<(int, string)>();
  internal int Points, Pawn, MapId;
  internal IntVec3 First, Second;
  internal CheatRun Copy() => new CheatRun { Path = new List<string>(Path), Choices = new List<(int, string)>(Choices), Points = Points, Pawn = Pawn, MapId = MapId, First = First, Second = Second };
 }

 /// <summary>This player's cheat that asks for more: "list" (with the options), "point" or "rect".</summary>
 internal sealed class CheatQuestion {
  internal CheatRun Run = new CheatRun();
  internal string Kind = "";
  internal List<string> Options = new List<string>();
 }

 internal static CheatQuestion? Question;
 internal static List<Window>? CheatWindows;
 internal static bool RectWanted;
#if RIMCOOP_QA
 /// <summary>The cheat sweep: every list takes its first usable entry.</summary>
 internal static bool QaAutoPick;
#endif

 internal static void GameAction(List<string> path, Map map, IntVec3 cell, Pawn? pawn, int points = NoPoint, IntVec3? second = null) =>
  SendCheat(new CheatRun { Path = path, MapId = map.uniqueID, First = cell, Second = second ?? cell, Pawn = pawn?.thingIDNumber ?? 0, Points = points });

 internal static void SendCheat(CheatRun run) {
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID == run.MapId);
  if (map == null) return;
  Question = null;
  var choices = string.Join("\u001e", run.Choices.Select(choice => choice.index + "\u001d" + choice.label));
  Send("game", map, run.Points + "|" + run.First.x + "|" + run.First.z + "|" + run.Second.x + "|" + run.Second.z + "|" + string.Join("\u001f", run.Path) + "|" + choices, target: run.Pawn);
 }

 static CheatRun? ReadRun(Intent c, Map map) {
  var parts = c.Option.Split(new[] { '|' }, 7);
  if (parts.Length != 7 || !int.TryParse(parts[0], out int points) || points < NoPoint || points > Rectangle ||
      !TryCell(parts[1], parts[2], map, out var first) || !TryCell(parts[3], parts[4], map, out var second)) return null;
  var run = new CheatRun { Points = points, First = first, Second = second, MapId = map.uniqueID, Pawn = c.Target, Path = parts[5].Split('\u001f').ToList() };
  foreach (var choice in parts[6].Split(new[] { '\u001e' }, StringSplitOptions.RemoveEmptyEntries)) {
   var pair = choice.Split(new[] { '\u001d' }, 2);
   if (pair.Length != 2 || !int.TryParse(pair[0], out int index)) return null;
   run.Choices.Add((index, pair[1]));
  }
  return run;
 }

 static List<(string label, bool tool, Action? run)> OptionsOf(Window window) {
  var list = new List<(string, bool, Action?)>();
  if (window is Dialog_DebugOptionListLister lister && AccessTools.Field(typeof(Dialog_DebugOptionListLister), "options")?.GetValue(lister) is System.Collections.IEnumerable options) {
   foreach (DebugMenuOption option in options) list.Add((option.label, option.mode == DebugMenuOptionMode.Tool, option.method));
  } else if (window is FloatMenu menu && AccessTools.Field(typeof(FloatMenu), "options")?.GetValue(menu) is List<FloatMenuOption> entries)
   foreach (var entry in entries) list.Add((entry.Label, false, entry.Disabled ? null : entry.action));
  return list;
 }

 static void Ask(Intent c, CheatRun run, string kind, List<string>? options = null) {
  if (c.Scope.Length == 0 || Session.IsLocalScope(c.Scope)) Question = new CheatQuestion { Run = run.Copy(), Kind = kind, Options = options ?? new List<string>() };
 }

 /// <summary>
 /// Runs what the action opened, in order: a list takes the next choice, a tool waiting for a click takes the
 /// next point. Returns an error, or null when done or when the sender has been asked for more.
 /// </summary>
 static string? Follow(Intent c, CheatRun run, string name) {
  var clicks = new Queue<IntVec3>();
  if (run.Points == OnePoint || run.Points == TwoPoints) clicks.Enqueue(run.First);
  if (run.Points == TwoPoints) clicks.Enqueue(run.Second);
  bool clicked = false;
  int chosen = 0;
  for (int step = 0; step < 20; step++) {
   if (RectWanted) { Ask(c, run, "rect"); Tell(c, "Dev.GameMore", name); return null; }
   var window = CheatWindows!.LastOrDefault();
   if (window != null) {
    CheatWindows!.Clear();
    var options = OptionsOf(window);
    if (options.Count == 0) return CoopUi.T("Dev.GameNeedsChoice", name);
#if RIMCOOP_QA
    if (QaAutoPick && chosen >= run.Choices.Count && options.FindIndex(o => o.run != null) is var pick && pick >= 0) {
     run.Choices.Add((pick, options[pick].label));
     Log.Message("[RimCoop QA CHEAT] choice " + options[pick].label);
    }
#endif
    if (chosen >= run.Choices.Count) { Ask(c, run, "list", options.Select(o => o.label).ToList()); Tell(c, "Dev.GameMore", name); return null; }
    var (index, label) = run.Choices[chosen++];
    if (index < 0 || index >= options.Count || options[index].label != label) index = options.FindIndex(o => o.label == label);
    if (index < 0 || options[index].run is not { } action) return CoopUi.T("Dev.GameMissing");
    if (options[index].tool) DebugTools.curTool = new DebugTool(label, action);
    else action();
    continue;
   }
   var tool = DebugTools.curTool;
   var aim = CheatAim;
   if (tool == null && aim == null) break;
   if (clicks.Count == 0) {
    if (clicked) break;   // such a tool arms itself again for the next use
    Ask(c, run, "point"); Tell(c, "Dev.GameMore", name); return null;
   }
   var cell = clicks.Dequeue();
   CheatMouse = cell.ToVector3Shifted();
   clicked = true;
   if (aim != null) {
    CheatAim = null;
    aim(cell);
    continue;
   }
   DebugTools.curTool = null;
   ((Action)AccessTools.Field(typeof(DebugTool), "clickAction").GetValue(tool))();
  }
  Tell(c, "Dev.GameRan", name);
  return null;
 }

 static string? ApplyGameAction(Intent c) {
  var map = MapOf(c);
  var run = map == null ? null : ReadRun(c, map);
  if (map == null || run == null) return CoopUi.T("Dev.GameMissing");
  string name = CheatNames.Of(run.Path[run.Path.Count - 1]);

  var game = Current.Game;
  var mapIndex = AccessTools.Field(typeof(Game), "currentMapIndex");
  var selected = AccessTools.Field(typeof(Selector), "selected")?.GetValue(Find.Selector) as System.Collections.IList;
  var previousMap = Find.CurrentMap;
  var previousSelection = selected?.Cast<object>().ToList();
  var previousTool = DebugTools.curTool;
  try {
   mapIndex.SetValue(game, Convert.ChangeType(Find.Maps.IndexOf(map), mapIndex.FieldType));
   selected?.Clear();   // each player has another selection
   CheatMouse = run.First.ToVector3Shifted();
   if (run.Points == Rectangle) CheatRect = CellRect.FromLimits(run.First, run.Second);
   RectWanted = false;
   var node = Walk(ActionsRoot(true), run.Path);
   if (node == null || !Shared(node) || !node.VisibleNow) return CoopUi.T("Dev.GameMissing");
   DebugTools.curTool = null;
   CheatWindows = new List<Window>();
   int tick = Find.TickManager.TicksGame;
   if (node.actionType == DebugActionType.ToolMapForPawns && node.pawnAction != null) {
    var pawns = map.thingGrid.ThingsListAt(run.First).OfType<Pawn>().Where(p => run.Pawn == 0 || p.thingIDNumber == run.Pawn).ToList();
    if (pawns.Count == 0) return CoopUi.T("Dev.GameMissing");
    foreach (var pawn in pawns) node.pawnAction(pawn);
   } else if (node.action != null) node.action();
   else return CoopUi.T("Dev.GameMissing");
   var failure = Follow(c, run, name);
   // Any other cheat that moved the clock is put back, for the same reason as "Increment time".
   if (Session.LockstepControllingClock && Find.TickManager.TicksGame != tick) {
    Find.TickManager.DebugSetTicksGame(tick);
    return CoopUi.T("Dev.GameClock", name);
   }
   return failure;
  } catch (Exception) when (IsComplex(run.Path) && run.Points == TwoPoints &&
   Math.Min(Math.Abs(run.Second.x - run.First.x), Math.Abs(run.Second.z - run.First.z)) + 1 < ComplexSide) {
   var area = CellRect.FromLimits(run.First, run.Second);
   return CoopUi.T("Dev.Warn.ComplexSmall", area.Width, area.Height, ComplexSide);
  } finally {
   CheatMouse = null;
   CheatRect = null;
   CheatWindows = null;
   CheatAim = null;
   RectWanted = false;
   DebugTools.curTool = previousTool;
   MapContext.Restore(game, previousMap);
   if (selected != null && previousSelection != null) {
    selected.Clear();
    foreach (var item in previousSelection) if (!(item is Thing thing) || !thing.Destroyed) selected.Add(item);
   }
  }
 }
}

/// <summary>Lists and developer windows a shared cheat opens are taken by the cheat itself and never shown.</summary>
[HarmonyPatch(typeof(WindowStack), nameof(WindowStack.Add))]
static class CheatWindowPatch {
 [HarmonyPriority(Priority.First)]
 static bool Prefix(Window window) {
  if (DevTools.CheatWindows == null || window == null) return true;
  var name = window.GetType().Name;
  if (!(window is FloatMenu) && !name.StartsWith("Dialog_Debug", StringComparison.Ordinal) && !name.StartsWith("Dialog_Dev", StringComparison.Ordinal)) return true;
  DevTools.CheatWindows.Add(window);
  return false;
 }
}

/// <summary>
/// The game's search for a drop pod cell never ends with a radius under 5: its step is then zero. "Drop pod raid at
/// location" offers such radii, and a shared run would freeze every player, so a cheat searches at least 5 cells out.
/// </summary>
[HarmonyPatch]
static class CheatDropRadiusPatch {
 static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(DropCellFinder))
  .Single(m => m.Name == nameof(DropCellFinder.TryFindDropSpotNear) && m.GetParameters().Length > 5 && m.GetParameters()[5].ParameterType == typeof(int));

 static void Prefix(ref int __5) {
  if (DevTools.CheatWindows != null && __5 >= 0 && __5 < 5) __5 = 5;
 }
}

/// <summary>A rectangle cheat run by a shared command takes the corners the sender chose.</summary>
[HarmonyPatch(typeof(DebugToolsGeneral), nameof(DebugToolsGeneral.GenericRectTool))]
static class CheatRectPatch {
 static bool Prefix(Action<CellRect> rectAction) {
  if (DevTools.CheatRect is { } rect) { rectAction(rect); return false; }
  if (DevTools.CheatWindows == null) return true;
  DevTools.RectWanted = true;
  return false;
 }
}

/// <summary>While a shared cheat runs, "the mouse" is the sender's cell on every computer.</summary>
[HarmonyPatch(typeof(UI), nameof(UI.MouseCell))]
static class CheatMouseCellPatch {
 static bool Prefix(ref IntVec3 __result) {
  if (!(DevTools.CheatMouse is { } mouse)) return true;
  __result = mouse.ToIntVec3();
  return false;
 }
}

[HarmonyPatch(typeof(UI), nameof(UI.MouseMapPosition))]
static class CheatMousePositionPatch {
 static bool Prefix(ref Vector3 __result) {
  if (!(DevTools.CheatMouse is { } mouse)) return true;
  __result = mouse;
  return false;
 }
}
}
