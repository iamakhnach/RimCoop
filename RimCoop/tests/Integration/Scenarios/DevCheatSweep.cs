#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Linq;
using LudeonTK;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The "s-dev-cheats" scenario: every cheat of the game that the developer window offers, run as a shared command
/// with the first choice of every list and a colonist's cell for every point. A "trying" line precedes each, so a
/// freeze names its cheat. -rimcoopqacheatfrom=N starts at entry N, -rimcoopqacheatskip=3,17 leaves entries out.
/// </summary>
internal static partial class DevTools {
 /// <summary>The runs of the sweep: kind and path (a menu gives its first, second and last entry).</summary>
 internal static List<string> QaCheats() {
  var found = new List<string>();
  void Walk(List<string> path, int depth) {
   var entries = GameEntries(path);
   if (path.Count > 0 && entries.Count > 3) entries = new List<DevEntry> { entries[0], entries[1], entries[entries.Count - 1] };
   foreach (var e in entries) {
    var next = new List<string>(path) { e.defName };
    if (e.Kind == "menu") { if (depth < 3) Walk(next, depth + 1); }
    else found.Add(e.Kind + "\u001f" + string.Join("\u001f", next));
   }
  }
  Walk(new List<string>(), 0);
  // Destroying the colony's map ends what can be tested, so it goes last.
  return found.OrderBy(e => e.Contains("\u001fDestroy Map") ? 1 : 0).ToList();
 }

 /// <summary>Every cheat of the game with what the window does with it, one log line each (source of docs/CHEATS.md).</summary>
 internal static void QaDumpCheats() {
  var root = ActionsRoot(true);
  if (root == null) return;
  root.TrySetupChildren();
  foreach (var node in root.children) {
   string name = CheatNames.Normal(node.label), spot = SpotOf(node.label, node.category);
   string verdict = OwnTools.Contains(name) ? "own" : spot.Length == 0 ? "category"
    : Unshared.Any(word => node.label.IndexOf(word, StringComparison.OrdinalIgnoreCase) >= 0) ? "local"
    : node.actionType == DebugActionType.ToolWorld ? "world"
    : Broken.Contains(name) || Fails(node) ? "failing" : name == "incrementtime" ? "clock"
    : !node.VisibleNow ? "hidden" : node.childGetter == null && node.children.Count == 0 && node.action == null && node.pawnAction == null ? "empty" : "yes";
   string shown = CheatNames.Of(node.LabelNow);
   Log.Message("[RimCoop QA DOC] " + string.Join("\t", verdict, node.category, spot, node.label, shown, name).Replace("\n", " "));
  }
 }

 /// <summary>Runs one sweep entry on this peer, inside a shared command.</summary>
 internal static void QaCheat(string entry, Map map, Pawn colonist, IntVec3 free) {
  var parts = entry.Split('\u001f');
  int number = int.Parse(parts[0]);
  string kind = parts[1], name = string.Join(" > ", parts.Skip(2));
  var cell = kind == "cell" || kind == "pawn" ? colonist.Position : free;
  // A complex needs a real rectangle: a tiny one is a bad input, not a broken cheat.
  // -rimcoopqacheatsmall keeps the tiny one, to see the message the player gets.
  int side = name.StartsWith("Spawn Complex", StringComparison.Ordinal) && !GenCommandLine.CommandLineArgPassed("rimcoopqacheatsmall") ? 40 : 2;
  var second = (cell + new IntVec3(side, 0, side)).ClampInsideMap(map);
  int points = kind == "rect" ? Rectangle : kind == "two" ? TwoPoints : OnePoint;
  Log.Message("[RimCoop QA CHEAT] " + number + " trying " + name + " (" + kind + ")");
  int tick = Find.TickManager.TicksGame;
  string? error;
  QaAutoPick = true;
  try {
   error = HostOrders.Apply(new Intent {
    Action = ActionKind.Dialog, Value = (int)DialogSync.Op.Mod, Def = "dev.game", Map = map.uniqueID.ToString(), Target = kind == "pawn" ? colonist.thingIDNumber : 0,
    Option = points + "|" + cell.x + "|" + cell.z + "|" + second.x + "|" + second.z + "|" + string.Join("\u001f", parts.Skip(2)) + "|",
   });
  } finally { QaAutoPick = false; }
  var left = new List<string>();
  if (Find.Targeter.IsTargeting) { left.Add("targeter"); Find.Targeter.StopTargeting(); }
  if (Find.WorldTargeter.IsTargeting) { left.Add("world-targeter"); Find.WorldTargeter.StopTargeting(); }
  if (Find.TilePicker.Active) { left.Add("tile-picker"); Find.TilePicker.StopTargeting(); }
  if (Find.DesignatorManager.SelectedDesignator != null) { left.Add("designator"); Find.DesignatorManager.Deselect(); }
  if (LongEventHandler.AnyEventNowOrWaiting) left.Add("long-event");
  if (Find.TickManager.TicksGame != tick) left.Add("ticks " + tick + "->" + Find.TickManager.TicksGame);
  foreach (var w in Find.WindowStack.Windows.Where(w => w.layer == WindowLayer.Dialog && w.GetType().Name != "ImmediateWindow").ToList()) {
   left.Add("window " + w.GetType().Name);
   w.Close(false);
  }
  Log.Message("[RimCoop QA CHEAT] " + number + " done " + (error ?? "ok") + (left.Count > 0 ? " LEFT " + string.Join(", ", left) : ""));
 }
}
}
#endif
