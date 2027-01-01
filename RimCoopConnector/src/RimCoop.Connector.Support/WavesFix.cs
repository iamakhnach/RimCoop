using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// RimWorld: Waves keeps the map of its shores in memory and builds it when something first draws the water, while
/// drifting, swim limits and path costs only read it if it is there: a computer that had not looked at the shore yet
/// simulated another sea. The shores are now built when a map finishes loading and brought up to date before every
/// tick of that map, the same on every computer.
/// </summary>
[ForMod(WavesShoreFix.PackageId)]
[HarmonyPatch]
static class WavesShoreFix {
 internal const string PackageId = "patrickschwarzer.waves";

 static Type? Field => AccessTools.TypeByName("RimWorldWaves.ShoreField");
 static MethodInfo? build;
 static FieldInfo? refreshed;

 static bool Prepare() {
  if (Field is not Type type) return false;
  build = AccessTools.Method(type, "For", new[] { typeof(Map) });
  refreshed = AccessTools.Field(type, "refreshed");
  return build != null && refreshed != null;
 }

 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Map), nameof(Map.FinalizeInit));
  yield return AccessTools.Method(typeof(Map), nameof(Map.MapPreTick));
 }

 static void Postfix(Map __instance, MethodBase __originalMethod) {
  if (__originalMethod.Name == nameof(Map.FinalizeInit)) Refresh(__instance);
 }

 static void Prefix(Map __instance, MethodBase __originalMethod) {
  if (__originalMethod.Name == nameof(Map.MapPreTick) && Session.LockstepControllingClock) Refresh(__instance);
 }

 static void Refresh(Map map) {
  // The mod brings the shores up to date once a frame; a frame can hold several ticks.
  var field = build!.Invoke(null, new object[] { map });
  refreshed!.SetValue(field, -1);
  build.Invoke(null, new object[] { map });
 }
}

/// <summary>Whether a pawn is at home in water was kept for 250 ticks from whenever it was first asked, by the screen
/// too. In the shared game it is asked anew every time.</summary>
[ForMod(WavesShoreFix.PackageId)]
[HarmonyPatch]
static class WavesAtHomeFix {
 static MethodInfo? Kept => AccessTools.Method("RimWorldWaves.AtHomeInWater:Is");
 static Func<Pawn, bool>? ask;

 static bool Prepare() {
  if (Kept == null || AccessTools.Method("RimWorldWaves.AtHomeInWater:Ask") is not { } method) return false;
  ask = AccessTools.MethodDelegate<Func<Pawn, bool>>(method);
  return true;
 }

 static MethodBase TargetMethod() => Kept!;

 static bool Prefix(Pawn __0, ref bool __result) {
  if (!Session.LockstepControllingClock || __0 == null) return true;
  __result = ask!(__0);
  return false;
 }
}
}
