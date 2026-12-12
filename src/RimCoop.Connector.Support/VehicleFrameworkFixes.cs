using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Vehicle Framework looks for a vehicle's path (on the map and on the world map) in a task on another thread
/// (TaskManager.Run) and picks the result up on a later tick. The tick on which a path arrives then depends on the
/// computer's speed and on thread timing, so two players' vehicles started to move on different ticks. Inside the
/// shared simulation the task now runs at once on the main thread (the way DeterministicPathfinding treats the game's
/// own paths) and is already complete when the vehicle asks. Outside the simulation nothing changes.
/// </summary>
[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleFrameworkPathsInline {
 // The class moved to CoreLib in the 1.7 builds of the mod.
 static MethodBase? Target => (AccessTools.TypeByName("CoreLib.Performance.TaskManager") ?? AccessTools.TypeByName("SmashTools.TaskManager")) is Type manager ? AccessTools.Method(manager, "Run", new[] { typeof(Action), typeof(CancellationToken) }) : null;
 static MethodBase TargetMethod() => Target!;
 static bool Prepare() => Target != null;

 static bool Prefix(Action action, CancellationToken token, ref Task __result) {
  if (!Session.LockstepControllingClock || !Session.InSimulation || !UnityData.IsInMainThread) return true;
  if (!token.IsCancellationRequested) {
   try { action(); }
   catch (Exception e) { Log.Error("[RimCoop] Vehicle Framework task failed: " + e); }
  }
  __result = Task.CompletedTask;
  return false;
 }
}

/// <summary>Vehicle Framework also updates its regions and path costs on a thread of its own per map. In co-op the
/// thread counts as unavailable, and the mod does the same work at once on the main thread (its own fallback).</summary>
[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleFrameworkRegionsInline {
 static MethodBase? Target => AccessTools.TypeByName("Vehicles.VehiclePathingSystem") is Type t ? AccessTools.PropertyGetter(t, "ThreadAvailable") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = false;
  return false;
 }
}
}
