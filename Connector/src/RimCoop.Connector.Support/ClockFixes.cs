using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Mods that decide something in the simulation by the computer's own clock or by a counter that is not saved:
///  - QualityBuilder keeps the colony's best building skill for ten real seconds: with a different value a builder is stopped on one computer only;
///  - Vanilla Expanded Framework ticks its special terrain until a time budget runs out, so a slower computer
///    ticks fewer cells;
///  - Worksites Expanded drops a trader stock generator from its loot rarity table when it runs slower than
///    1 ms on average, and cuts the sampling short after 5 s: a slower computer gets other loot;
/// </summary>
internal static class ClockFixes {
 internal const string QualityBuilder = "hatti.qualitybuilder";
 internal const string VanillaExpanded = "OskarPotocki.VanillaFactionsExpanded.Core";
 internal const string Worksites = WorksitesSupport.PackageId;

 // The type's own method first: by name alone Harmony may return the game's method of the base class.
 internal static MethodInfo? Method(string type, string name) => AccessTools.TypeByName(type) is Type t ? AccessTools.DeclaredMethod(t, name) ?? AccessTools.Method(t, name) : null;
}

[ForMod(ClockFixes.QualityBuilder)]
[HarmonyPatch]
static class QualityBuilderSkillClockPatch {
 static readonly MethodInfo? best = ClockFixes.Method("QualityBuilder.QualityBuilder", "getBestConstructorSkill");
 static MethodInfo? Target => ClockFixes.Method("QualityBuilder.QualityBuilderModSettings", "getBestConstructionSkillCached");
 static bool Prepare() => best != null && Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Map __0, ref int __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = (int)best!.Invoke(null, new object[] { __0 });
  return false;
 }
}

[ForMod(ClockFixes.VanillaExpanded)]
[HarmonyPatch]
static class VanillaExpandedTerrainBudgetPatch {
 static MethodInfo? Target => ClockFixes.Method("VEF.Maps.SpecialTerrainList", "TerrainUpdate");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 // The loop also stops after a sixth of the cells: without the time budget every computer does exactly that many.
 static void Prefix(ref long __0) { if (Session.LockstepControllingClock) __0 = long.MaxValue; }
}

// Applied early: the mod builds its table once per game launch and keeps it.
[ForMod(ClockFixes.Worksites)]
[PatchEarly]
[HarmonyPatch]
static class WorksitesLootSpeedPatch {
 static MethodInfo? Target => ClockFixes.Method("MiningOutpost.Loot.LootRarity", "IsTooSlow");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result) { __result = false; return false; }
}

[ForMod(ClockFixes.Worksites)]
[PatchEarly]
[HarmonyPatch]
static class WorksitesLootTimeLimitPatch {
 static MethodInfo? Target => ClockFixes.Method("MiningOutpost.Loot.LootRarity", "ElapsedMs");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref long __result) { __result = 0; return false; }
}

/// <summary>Ancot and Ariandel Library look at the map the player has open where the simulation needs a map (the
/// tile of a trader's stock or of a date, the source of a pocket map): in co-op it is the first home map.</summary>
[HarmonyPatch]
static class LibraryOpenMapPatch {
 static readonly (string type, string method)[] list = {
  ("AriandelLibrary.SituationManager", "BuildCompletedDateText"),
  ("AriandelLibrary.ShroudOutcomeComp_PocketMap", "GeneratePocketMap"),
  ("AncotLibrary.ThingSetMaker_TraderStockCustom", "Generate"),
 };
 static IEnumerable<MethodBase> Targets() => list.Select(x => ClockFixes.Method(x.type, x.method)).Where(m => m != null)!;
 static bool Prepare() => Targets().Any();
 static IEnumerable<MethodBase> TargetMethods() => Targets();

 static Map? Shared() => Session.LockstepControllingClock ? Find.AnyPlayerHomeMap ?? Find.Maps.FirstOrDefault() : Find.CurrentMap;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
  var current = AccessTools.PropertyGetter(typeof(Find), nameof(Find.CurrentMap));
  var shared = AccessTools.Method(typeof(LibraryOpenMapPatch), nameof(Shared));
  foreach (var i in code) {
   if (i.Calls(current)) { i.opcode = OpCodes.Call; i.operand = shared; }
   yield return i;
  }
 }
}
}
