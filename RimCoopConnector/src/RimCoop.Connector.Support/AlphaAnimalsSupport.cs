using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
internal static class AlphaAnimalsSupport {
 internal const string PackageId = "sarg.alphaanimals";
}

/// <summary>
/// Alpha Animals, the anima seed: the chosen cell is kept in a field of the item only on the computer that aimed, and the
/// planting job is made from that field when the seed is used. The use job carries the same cell as its second target,
/// so every computer takes it from there.
/// </summary>
[ForMod(AlphaAnimalsSupport.PackageId)]
[HarmonyPatch]
static class AlphaAnimalsSeedPatch {
 static MethodBase? Target => AccessTools.TypeByName("AlphaBehavioursAndEvents.CompTargetable_Ground") is { } t ? AccessTools.DeclaredMethod(t, "DoEffect") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, Pawn __0) {
  if (!Session.LockstepControllingClock || __0?.CurJob?.targetB is not { IsValid: true } cell) return;
  AccessTools.Field(__instance.GetType(), "target")?.SetValue(__instance, cell);
 }
}

/// <summary>
/// The black hive mound picks its insects from a static list that grows with every mound that appears and is never put
/// back: a computer that had been playing picked other insects than one that had just joined.
/// </summary>
[ForMod(AlphaAnimalsSupport.PackageId)]
[HarmonyPatch]
static class AlphaAnimalsMoundListPatch {
 static MethodInfo? Reset => AccessTools.TypeByName("AlphaBehavioursAndEvents.Building_BlackHiveMound") is { } t ? AccessTools.DeclaredMethod(t, "ResetStaticData") : null;
 static bool Prepare() => Reset != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
 static void Prefix() => Reset?.Invoke(null, null);
}

/// <summary>
/// A hungry mime raises the hunger factor in the stage of its hediff def, which all mimes share and which survives loading a
/// game. In a shared game the loaded values come back each time a game starts loading.
/// </summary>
[ForMod(AlphaAnimalsSupport.PackageId)]
[HarmonyPatch]
static class AlphaAnimalsMimeStagePatch {
 static List<(HediffStage stage, float offset)>? stages;
 static bool Prepare() => AccessTools.TypeByName("AlphaBehavioursAndEvents.HediffCompProperties_Mime") != null;
 static IEnumerable<MethodBase> TargetMethods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
 static void Prefix() {
  // The first call is before the first game of the launch: nothing has touched the defs yet.
  stages ??= DefDatabase<HediffDef>.AllDefsListForReading
   .Where(d => d.comps != null && d.stages != null && d.comps.Any(c => c.GetType().Name == "HediffCompProperties_Mime"))
   .SelectMany(d => d.stages).Select(s => (s, s.hungerRateFactorOffset)).ToList();
  foreach (var (stage, offset) in stages) stage.hungerRateFactorOffset = offset;
 }
}
}
