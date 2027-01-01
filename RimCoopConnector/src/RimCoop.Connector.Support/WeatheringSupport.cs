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
///  - The restore job took its amount of work from those marks too: in co-op it is always the full amount.
///  - The mod's effects (slower benches and doors, beauty, cleanliness) are computed from histories it writes from the
///    frame update and while drawing: they do not work in co-op, the look does.
///  - "Start from now" (the first-time question and the settings button) is sent to every computer.
///  - The mod ends restore jobs when it saves, which only the saving computer would do: not in co-op.
/// </summary>
internal static class WeatheringSupport {
 internal const string PackageId = "jongsh.weathering";

 static Type? tool;
 static MethodInfo? ground, byHandThing, byHandCell;
 static PropertyInfo? thingMark, cellMark;

 internal static void Register() {
  if (WeatheringResetPatch.Target != null) MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(WeatheringSupport), nameof(StartFromNow)));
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

 internal static void StartFromNow(Map map, bool ownedOnly) {
  var upkeep = map.components.FirstOrDefault(c => c.GetType() == WeatheringResetPatch.Target!.DeclaringType);
  if (upkeep != null) WeatheringResetPatch.Target!.Invoke(upkeep, new object[] { ownedOnly });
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

[ForMod(WeatheringSupport.PackageId)]
[HarmonyPatch]
static class WeatheringWorkAmountPatch {
 static MethodBase? Target => AccessTools.TypeByName("Weathering.Upkeep.JobDriver_RestoreAppearance") is Type job ? AccessTools.DeclaredMethod(job, "DrawnOn") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // Zero is what the mod itself uses for a place it has not drawn: the full amount of work.
 static bool Prefix(ref byte __result) {
  if (!Session.LockstepActive) return true;
  __result = 0; return false;
 }
}

[ForMod(WeatheringSupport.PackageId)]
[HarmonyPatch]
static class WeatheringEffectsPatch {
 static IEnumerable<MethodBase> Methods() {
  if (AccessTools.TypeByName("Weathering.Effects.StatPart_Weathering") is Type part)
   foreach (var m in AccessTools.GetDeclaredMethods(part).Where(m => m.Name == "TransformValue" || m.Name == "ExplanationPart")) yield return m;
  if (AccessTools.TypeByName("Weathering.Effects.EffectsSwitch") is Type effects && AccessTools.DeclaredMethod(effects, "Frame") is MethodInfo frame) yield return frame;
 }
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 // ExplanationPart then returns null: no line in the stat's explanation.
 static bool Prefix() => !Session.LockstepActive;
}

[ForMod(WeatheringSupport.PackageId)]
[HarmonyPatch]
static class WeatheringSaveJobsPatch {
 static MethodBase? Target => AccessTools.TypeByName("Weathering.Upkeep.MapComponent_WeatheringUpkeep") is Type upkeep ? AccessTools.DeclaredMethod(upkeep, "EndRestoreJobs") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !Session.LockstepControllingClock;
}

[ForMod(WeatheringSupport.PackageId)]
[HarmonyPatch]
static class WeatheringResetPatch {
 internal static MethodInfo? Target => AccessTools.TypeByName("Weathering.Upkeep.MapComponent_WeatheringUpkeep") is Type upkeep ? AccessTools.DeclaredMethod(upkeep, "ResetAll") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // The message that follows on the clicking computer counts 0: the work is done when the command arrives.
 static bool Prefix(MapComponent __instance, bool __0, ref int __result) {
  if (!Session.LockstepActive || Session.InSimulation) return true;
  WeatheringSupport.StartFromNow(__instance.map, __0);
  __result = 0; return false;
 }
}
}

