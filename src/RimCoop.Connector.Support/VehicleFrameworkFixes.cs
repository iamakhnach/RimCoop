using System;
using System.Reflection;
using System.Threading;
using System.Threading.Tasks;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Vehicle Framework looks for a vehicle's path (on the map and on the world map) in a task on another thread
/// (SmashTools.TaskManager.Run) and picks the result up on a later tick. The tick on which a path arrives then depends on the
/// computer's speed and on thread timing, so two players' vehicles started to move on different ticks. Inside the
/// shared simulation the task now runs at once on the main thread (the way DeterministicPathfinding treats the game's
/// own paths) and is already complete when the vehicle asks. Outside the simulation nothing changes.
/// </summary>
[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleFrameworkPathsInline {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("SmashTools.TaskManager"), "Run", new[] { typeof(Action), typeof(CancellationToken) });
 static bool Prepare() => TargetMethod() != null;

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
}
