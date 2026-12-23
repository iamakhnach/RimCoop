using System;
using System.Collections.Generic;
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
}
