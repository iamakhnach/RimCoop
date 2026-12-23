using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// MinifyEverything swaps a build blueprint for an install blueprint as soon as someone asks for the delivery job,
/// and the right-click menu asks for it too: looking at a blueprint changed the world on that computer only.
/// In co-op the swap is left to the colonists' own work search, which every computer runs the same way.
/// </summary>
[ForMod(MinifyEverythingFix.PackageId)]
[HarmonyPatch]
static class MinifyEverythingFix {
 internal const string PackageId = "erdelf.minifyeverything";

 [ThreadStatic] static bool ordered;

 static MethodInfo? Swap => AccessTools.Method("MinifyEverything.MinifyEverything:JobOnThingPrefix");
 static bool Prepare() => Swap != null;
 static MethodBase TargetMethod() => Swap!;

 static bool Prefix(ref bool __result) {
  if (!Session.LockstepControllingClock || (Session.InSimulation && !ordered)) return true;
  // Their method is a prefix of the game's one: true lets the game's job run unchanged.
  __result = true;
  return false;
 }

 [ForMod(MinifyEverythingFix.PackageId)]
 [HarmonyPatch(typeof(WorkGiver_ConstructDeliverResourcesToBlueprints), nameof(WorkGiver_ConstructDeliverResourcesToBlueprints.JobOnThing))]
 static class Forced {
  [HarmonyPriority(Priority.First)]
  static void Prefix(bool forced) => ordered = forced;
  static void Finalizer() => ordered = false;
 }
}
}
