using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Weathering.
///  - The "restore appearance" tool picks what has weathered from the marks drawn on the clicking player's computer:
///    the command carries the picked things and cells, not the dragged rectangle.
///  - Automatic restoration looks at those drawn marks, from the frame update and within a time budget, so two
///    computers would order different work: it does not run in co-op (the tool itself does).
/// </summary>
internal static class WeatheringSupport {
 internal const string PackageId = "jongsh.weathering";

 static Type? tool;
 static MethodInfo? ground, byHandThing, byHandCell;
 static PropertyInfo? thingMark, cellMark;

 internal static void Register() {
  tool = AccessTools.TypeByName("Weathering.Upkeep.Designator_RestoreAppearance");
  var upkeep = AccessTools.TypeByName("Weathering.Upkeep.MapComponent_WeatheringUpkeep");
  var defs = AccessTools.TypeByName("Weathering.Upkeep.UpkeepDefs");
  if (tool != null) ground = AccessTools.Method(tool, "CanDesignateGround");
  if (upkeep != null) {
   byHandThing = AccessTools.Method(upkeep, "DesignatedByHand", new[] { typeof(Map), typeof(Thing) });
   byHandCell = AccessTools.Method(upkeep, "DesignatedByHand", new[] { typeof(Map), typeof(IntVec3) });
  }
  if (defs != null) { thingMark = AccessTools.Property(defs, "Designation"); cellMark = AccessTools.Property(defs, "BridgeDesignation"); }
  if (tool == null || ground == null || byHandThing == null || byHandCell == null || thingMark == null || cellMark == null) {
   Log.Warning("[RimCoop] Weathering has changed: its restore tool is not synchronized."); return;
  }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(WeatheringSupport), nameof(Restore)));
  DesignatorHooks.All.Add(Hook);
  Log.Message("[RimCoop] Co-op support for Weathering enabled.");
 }

 static DesignatorHook Hook(Designator d, string method, object[] args) {
  if (d.GetType() != tool) return DesignatorHook.None;
  var map = Find.CurrentMap;
  if (map == null) return DesignatorHook.None;
  var things = new List<Thing>();
  var cells = new List<IntVec3>();
  if (method == "DesignateThing") {
   if (args[0] is Thing t && d.CanDesignateThing(t).Accepted) things.Add(t);
  } else {
   foreach (var c in method == "DesignateMultiCell" ? (IEnumerable<IntVec3>)args[0] : new[] { (IntVec3)args[0] }) {
    if (!c.InBounds(map)) continue;
    things.AddRange(map.thingGrid.ThingsListAt(c).Where(t => !things.Contains(t) && d.CanDesignateThing(t).Accepted));
    if ((bool)ground!.Invoke(null, new object[] { map, c })) cells.Add(c);
   }
  }
  var any = things.Count > 0 || cells.Count > 0;
  if (any) Restore(map,
   string.Join(",", things.Select(t => t.thingIDNumber.ToString(CultureInfo.InvariantCulture))),
   string.Join(",", cells.Select(c => map.cellIndices.CellToIndex(c).ToString(CultureInfo.InvariantCulture))));
  d.Finalize(any);
  return DesignatorHook.Handled;
 }

 /// <summary>The mod's own orders (Designator_RestoreAppearance) for what the player picked.</summary>
 static void Restore(Map map, string things, string cells) {
  var thingDef = (DesignationDef?)thingMark!.GetValue(null);
  var cellDef = (DesignationDef?)cellMark!.GetValue(null);
  var ids = new HashSet<int>(Numbers(things));
  if (thingDef != null)
   foreach (var t in map.listerThings.AllThings.Where(t => ids.Contains(t.thingIDNumber)).ToList()) {
    if (!t.Spawned || map.designationManager.DesignationOn(t, thingDef) != null) continue;
    byHandThing!.Invoke(null, new object[] { map, t });
    map.designationManager.AddDesignation(new Designation(t, thingDef));
   }
  if (cellDef != null)
   foreach (var index in Numbers(cells)) {
    if (index < 0 || index >= map.cellIndices.NumGridCells) continue;
    var c = map.cellIndices.IndexToCell(index);
    if (map.designationManager.DesignationAt(c, cellDef) != null) continue;
    byHandCell!.Invoke(null, new object[] { map, c });
    map.designationManager.AddDesignation(new Designation(c, cellDef));
   }
 }

 static IEnumerable<int> Numbers(string list) => list.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries).Select(v => int.Parse(v, CultureInfo.InvariantCulture));
}

[ForMod(WeatheringSupport.PackageId)]
[HarmonyPatch]
static class WeatheringAutoRestorePatch {
 static IEnumerable<MethodBase> Methods() => AccessTools.TypeByName("Weathering.Upkeep.AutoRestore") is Type auto
  ? AccessTools.GetDeclaredMethods(auto).Where(m => m.Name == "Step" || m.Name == "StepCells") : Enumerable.Empty<MethodBase>();
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static bool Prefix() => !Session.LockstepControllingClock && !Session.LockstepInputActive;
}
}
