using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Universal guard against "the simulation reads what THIS player looks at". Every player has their own
/// current map and camera, so any game code that asks Find.CurrentMap or the camera rectangle while the shared
/// simulation runs can decide differently on each computer (found by an IL sweep of 1.7: fog reveal letters,
/// raiders emerging from water, ...). Two layers, so a new case of this class is closed without a new patch:
///  1. <see cref="SimMap.Run"/>: while a batch of commands and ticks runs, Find.CurrentMap is the same map on
///     every peer (the first player home map, or the first map), not the one on screen.
///  2. <see cref="SimMap.ViewRect"/>: where the game turns the camera into a decision (CellRect.ViewRect), the
///     simulation sees an empty view: nothing counts as watched.
/// </summary>
static class SimMap {
 /// <summary>The map every peer reports as "current" inside the simulation; null when there are no maps.</summary>
 internal static Map? Canonical() {
  var maps = Find.Maps;
  for (int i = 0; i < maps.Count; i++) if (maps[i].IsPlayerHome) return maps[i];
  return maps.Count > 0 ? maps[0] : null;
 }

 /// <summary>The map on this player's screen while the simulation runs: only for what is shown or heard, never for a decision.</summary>
 internal static Map? Viewed { get; private set; }

 /// <summary>Runs the shared simulation step with a peer-independent current map, then shows the player their own map again.</summary>
 internal static void Run(Action step) {
  var game = Current.Game;
  var pin = game == null ? null : Canonical();
  Viewed = game == null ? null : Find.CurrentMap;
  if (pin == null || ReferenceEquals(Find.CurrentMap, pin)) { step(); return; }
  var previous = Find.CurrentMap;
  try { MapContext.Run(pin, () => { step(); return 0; }); }
  finally { if (ReferenceEquals(Current.Game, game)) MapContext.Restore(game, previous); }
 }

 internal static CellRect ViewRect(Map map) => Session.InSimulation ? CellRect.Empty : CellRect.ViewRect(map);

 /// <summary>Raiders arrive on the map of the incident, not on the map a player has open.</summary>
 internal static Map IncidentMap(IncidentParms parms) => parms?.target as Map ?? Find.CurrentMap;
}

/// <summary>
/// FogGrid.NotifyAreaRevealed sends the "area revealed" letter only when the unfogged cells were not all on
/// somebody's screen. FloodUnfog asked the camera, so the letter (and the letter counter) existed on one peer only.
/// </summary>
[HarmonyPatch(typeof(FloodFillerFog), nameof(FloodFillerFog.FloodUnfog))]
static class FogViewRectPatch {
 static readonly MethodInfo viewRect = AccessTools.Method(typeof(CellRect), nameof(CellRect.ViewRect), new[] { typeof(Map) });
 static readonly MethodInfo simViewRect = AccessTools.Method(typeof(SimMap), nameof(SimMap.ViewRect));

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  bool done = false;
  foreach (var i in instructions) {
   if (i.Calls(viewRect)) { i.operand = simViewRect; done = true; }
   yield return i;
  }
  if (!done) Log.Warning("[RimCoop] Could not find the fog reveal view rectangle.");
 }
}

/// <summary>PawnsArrivalModeWorker_EmergeFromWater.Arrive queued its spawns on Find.CurrentMap.</summary>
[HarmonyPatch]
static class EmergeFromWaterMapPatch {
 static MethodBase? TargetMethod() => AccessTools.Method("RimWorld.PawnsArrivalModeWorker_EmergeFromWater:Arrive");
 static bool Prepare() => TargetMethod() != null;
 static readonly MethodInfo currentMap = AccessTools.PropertyGetter(typeof(Find), nameof(Find.CurrentMap));
 static readonly MethodInfo incidentMap = AccessTools.Method(typeof(SimMap), nameof(SimMap.IncidentMap));

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  foreach (var i in instructions) {
   if (i.Calls(currentMap)) {
    yield return new CodeInstruction(OpCodes.Ldarg_2).WithLabels(i.labels).WithBlocks(i.blocks);
    i.labels.Clear(); i.blocks.Clear();
    i.opcode = OpCodes.Call; i.operand = incidentMap;
   }
   yield return i;
  }
 }
}

/// <summary>
/// Requests answered by the host alone (information, menus, inspections) run the game's UI code, which may draw
/// from the shared Rand. They must leave the stream as they found it, or the host's differs from the guests'.
/// </summary>
static class HostOnlyScope {
 internal static T Run<T>(Func<T> request) {
  if (!Session.LockstepControllingClock) return request();
  Rand.PushState();
  try { return request(); } finally { Rand.PopState(); }
 }
}
}
