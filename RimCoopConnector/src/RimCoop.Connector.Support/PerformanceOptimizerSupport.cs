using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Performance Optimizer keeps game values for some ticks ("cache with refresh rate") and slows some updates down
/// ("throttle"). Its caches were filled by whoever asked first, the interface included, so two players got different
/// values on the same tick. In co-op they are filled and read by the shared simulation only: a call from the interface
/// runs the game's own method and leaves the cache alone. The mod empties every cache when a game loads, and every
/// co-op checkpoint is loaded by all players, the host too, so the caches start equal and stay equal. Caches that only
/// serve the interface (colonist bar icons, buttons, minimap) work as in a solo game. Settings (which optimizations,
/// how often) must match between players, as for any mod; RimCoop compares them on joining.
/// </summary>
internal static class PerformanceOptimizerSupport {
 internal const string PackageId = "Taranchuk.PerformanceOptimizer";

 /// <summary>The optimizations whose values the simulation reads.</summary>
 static readonly string[] Simulated = {
  "CompOverseerSubject_CanGoFeral", "Frame_WorkToBuild", "GenCelestial_CurCelestialSunGlow", "MoodThresholdExtensions_CurrentMoodThresholdFor",
  "PawnUtility_IsInvisible", "ForbidUtility_IsForbidden", "PlantFallColors_GetFallColorFactor", "Pawn_InteractionsTracker_CurrentSocialMode",
  "SkillRecord_LearnRateFactor", "IdeoUtility_GetStyleDominance", "MentalBreaker_BreakThresholdExtreme", "Need_Beauty_CurrentInstantBeauty",
  "PawnCollisionPosOffsetFor", "PawnUtility_IsTeetotaler", "QuestUtility_IsQuestLodger", "ThoughtHandler_TotalMoodOffset",
  "Precept_RoleSingle_RecacheActivity", "Precept_RoleMulti_RecacheActivity", "JobGiver_ConfigurableHostilityResponse", "Plant_TickLong",
 };

 static Type? Named(string name) => AccessTools.TypeByName("PerformanceOptimizer." + name);
 static MethodInfo? Declared(Type? type, string name) => type == null ? null : AccessTools.DeclaredMethod(type, name);

 static IEnumerable<MethodInfo> Patches(string name) => Simulated.Select(n => Declared(Named("Optimization_" + n), name)).Where(m => m != null).Select(m => m!);
 internal static IEnumerable<MethodBase> Reads => Patches("Prefix").Where(m => m.ReturnType == typeof(bool)).Cast<MethodBase>();
 internal static IEnumerable<MethodBase> Writes => Patches("Postfix").Where(m => m.ReturnType == typeof(void)).Cast<MethodBase>();

 internal static readonly MethodInfo? Forget = Declared(Named("Optimization_PawnUtility_IsInvisible"), "ClearCache");
 internal static readonly MethodInfo? ButtonPressed = Declared(Named("Optimization_InspectGizmoGrid_DrawInspectGizmoGridFor"), "ResetSelectable");

 internal static bool Available => Reads.Any() && Writes.Any();

 /// <summary>A call from outside the shared simulation in a co-op game.</summary>
 internal static bool Outside => Session.LockstepControllingClock && !Session.InSimulation;

 /// <summary>The caches that a button press may empty: those of the interface. The mod also empties "is forbidden",
 /// which the simulation reads, so on the pressing computer only it would be refilled at another tick.</summary>
 internal static void ForgetInterface() {
  foreach (var name in new[] { "BuildCopyCommandUtility_FindAllowedDesignator", "Designator_CreateReverseDesignationGizmo", "InspectGizmoGrid_DrawInspectGizmoGridFor" })
   if (Named("Optimization_" + name) is { } type && AccessTools.Field(type, "cachedResults")?.GetValue(null) is IDictionary cache) cache.Clear();
 }

 /// <summary>The mod put its patches in place before ours: they are built again, so that they call the guarded methods.</summary>
 internal static void Register() {
  var settings = Named("PerformanceOptimizerSettings");
  if (settings == null || AccessTools.Field(settings, "optimizations")?.GetValue(null) is not IList list) return;
  var optimization = Named("Optimization")!;
  var unpatch = AccessTools.Method(optimization, "UnPatchAll");
  var apply = AccessTools.Method(optimization, "Apply");
  var patched = AccessTools.Field(optimization, "patchedMethods");
  if (unpatch == null || apply == null || patched == null) { Log.Warning("[RimCoop] Performance Optimizer has changed: its patches could not be rebuilt."); return; }
  foreach (var o in list) {
   if (o == null || !o.GetType().Name.StartsWith("Optimization_", StringComparison.Ordinal) || !Simulated.Contains(o.GetType().Name.Substring("Optimization_".Length))) continue;
   if (patched.GetValue(o) is not ICollection methods || methods.Count == 0) continue;
   unpatch.Invoke(o, null);
   apply.Invoke(o, null);
  }
 }
}

[ForMod(PerformanceOptimizerSupport.PackageId)]
[HarmonyPatch]
static class PerformanceOptimizerReadPatch {
 static bool Prepare() => PerformanceOptimizerSupport.Available;
 static IEnumerable<MethodBase> TargetMethods() => PerformanceOptimizerSupport.Reads;
 // The mod's prefix answers "run the game's method": outside the simulation that is the whole answer.
 static bool Prefix(ref bool __result) {
  if (!PerformanceOptimizerSupport.Outside) return true;
  __result = true;
  return false;
 }
}

[ForMod(PerformanceOptimizerSupport.PackageId)]
[HarmonyPatch]
static class PerformanceOptimizerWritePatch {
 static bool Prepare() => PerformanceOptimizerSupport.Available;
 static IEnumerable<MethodBase> TargetMethods() => PerformanceOptimizerSupport.Writes;
 static bool Prefix() => !PerformanceOptimizerSupport.Outside;
}

[ForMod(PerformanceOptimizerSupport.PackageId)]
[HarmonyPatch]
static class PerformanceOptimizerForgetPatch {
 static bool Prepare() => PerformanceOptimizerSupport.Forget != null;
 static MethodBase TargetMethod() => PerformanceOptimizerSupport.Forget!;
 static bool Prefix() => !PerformanceOptimizerSupport.Outside;
}

[ForMod(PerformanceOptimizerSupport.PackageId)]
[HarmonyPatch]
static class PerformanceOptimizerButtonPatch {
 static bool Prepare() => PerformanceOptimizerSupport.ButtonPressed != null;
 static MethodBase TargetMethod() => PerformanceOptimizerSupport.ButtonPressed!;
 static bool Prefix() {
  if (!PerformanceOptimizerSupport.Outside) return true;
  PerformanceOptimizerSupport.ForgetInterface();
  return false;
 }
}
}
