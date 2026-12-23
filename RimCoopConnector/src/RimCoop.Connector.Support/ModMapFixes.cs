using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Mods that read Find.CurrentMap (the map this player's camera shows) inside the simulation, where the map of
/// the thing itself is meant. With two players on different maps each computer then did something else:
///  - Vanilla Furniture Expanded - Props and Decor: a prop that costs silver took it from the stockpiles of the map
///    in view when it was built, and was removed again when that map had too little;
///  - Vanilla Genetics Expanded: a random item spawner (CompRandomItemSpawner) turned into its item only when the map in
///    view had colonists;
///  - Vehicle Framework: the reinforcements of a crash site brought a raid sized by the wealth of the map in view.
///  - Combat Extended: a raid in answer to shelling was prepared for, and sent to, the map in view;
///  - Vanilla Furniture Expanded - Spacer: the repair effect of stored items appeared only on the map in view;
/// Each of these now reads the map of the building, the comp's parent or the crash site,
/// or the map the raid was asked for.
/// </summary>
static class ModMapFixes {
 internal const string PropsAndDecor = "VanillaExpanded.VFEPropsandDecor";
 internal const string GeneticsExpanded = "VanillaExpanded.VGeneticsE";
 internal const string VehicleFramework = "SmashPhil.VehicleFramework";

 static readonly MethodInfo currentMap = AccessTools.PropertyGetter(typeof(Find), nameof(Find.CurrentMap));

 /// <summary>Each read of Find.CurrentMap becomes <paramref name="own"/> (which leaves a Map on the stack, from "this").</summary>
 internal static IEnumerable<CodeInstruction> OwnMap(IEnumerable<CodeInstruction> instructions, Func<IEnumerable<CodeInstruction>> own) {
  foreach (var i in instructions) {
   if (!i.Calls(currentMap)) { yield return i; continue; }
   bool first = true;
   foreach (var replacement in own()) {
    if (first) { replacement.labels.AddRange(i.labels); replacement.blocks.AddRange(i.blocks); first = false; }
    yield return replacement;
   }
  }
 }
}

[ForMod(ModMapFixes.PropsAndDecor)]
[HarmonyPatch]
static class PropsSilverOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VFEProps.Building_SubstractsSilver", "CheckSilverInMap", "RemoveSilverFromMap");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Map))) });
}

[ForMod(ModMapFixes.GeneticsExpanded)]
[HarmonyPatch]
static class RandomItemSpawnerOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("GeneticRim.CompRandomItemSpawner", "CompTickInterval");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] {
   new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(ThingComp), nameof(ThingComp.parent))),
   new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Map))) });
}

[ForMod(ModMapFixes.VehicleFramework)]
[HarmonyPatch]
static class CrashSiteReinforcementsOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("Vehicles.World.CrashSite", "ReinforcementsArrived");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Call, AccessTools.PropertyGetter(typeof(MapParent), nameof(MapParent.Map))) });
}

[ForMod("VanillaExpanded.VFESpacer")]
[HarmonyPatch]
static class RepairStoredOwnMap {
 // The repair effect was made only when the map of the storage was the map in view.
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("MFSpacer.CompRepairStored", "TickInterval");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] {
   new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(ThingComp), nameof(ThingComp.parent))),
   new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.MapHeld))) });
}

[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CounterRaidOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("CombatExtended.WorldObjects.HostilityRaider", "TryRaid");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Ldarg_1) });
}
}
