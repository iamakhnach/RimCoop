using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Places in Vanilla Expanded mods where the shared game still depended on what one player was looking at
/// (found by reading the mods' code again, 12.12.2026). Each of them now reads the thing's own map.
///  - Framework: a beam projectile (ExpandableProjectile) ticked more or less often depending on the map in view, so it
///    dealt its damage on other ticks; the base mod fixes the tick rate of the game's classes, not of a mod's own override;
///  - Framework (KCSG): a falling structure threw dust and rolled the shared random numbers only for the player looking at it;
///  - Framework: monsters that appear with a group were given to the group of the map in view;
///  - Events Expanded and Exploration Expanded: deep snow that was destroyed added its snow to the map in view.
/// </summary>
static class ViewFixes {
 /// <summary>"this.Map" in place of Find.CurrentMap (also right for a static method whose first argument is the pawn).</summary>
 internal static IEnumerable<CodeInstruction> FirstArgumentsMap(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] {
   new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Map))) });
}

[ForMod(ClockFixes.VanillaExpanded)]
[HarmonyPatch]
static class VefViewMapPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var m in ModFixes.DeclaredMethods("VEF.Weapons.ExpandableProjectile", "get_UpdateRateTicks")) yield return m;
  foreach (var m in ModFixes.DeclaredMethods("KCSG.KCSG_Skyfaller", "Tick", "SaveImpact")) yield return m;
  foreach (var m in ModFixes.DeclaredMethods("VEF.Monsters.MonsterAttributeUtility", "PostPawnSpawn")) yield return m;
 }
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => ViewFixes.FirstArgumentsMap(instructions);
}

[ForMod("VanillaExpanded.VEE")]
[HarmonyPatch]
static class EventsDeepSnowOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VEE.DeepSnow", "Destroy");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => ViewFixes.FirstArgumentsMap(instructions);
}

[ForMod("VanillaExpanded.VExplorationE")]
[HarmonyPatch]
static class ExplorationDenseSnowOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VanillaExplorationExpanded.DenseSnow", "Destroy");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) => ViewFixes.FirstArgumentsMap(instructions);
}

/// <summary>
/// Vanilla Factions Expanded - Tribals holds back the recalculation of the colony's ideoligions while one of its two
/// windows is open. A window is one player's screen: the others recalculated, that one did not. In co-op it always runs.
/// </summary>
[ForMod("OskarPotocki.VFE.Tribals")]
[HarmonyPatch]
static class TribalsIdeoWindowPatch {
 static MethodBase? Target => AccessTools.Method(AccessTools.TypeByName("VFETribals.FactionIdeosTracker_RecalculateIdeosBasedOnPlayerPawns_Patch"), "Prefix");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = true;
  return false;
 }
}

/// <summary>
/// Vanilla Genetics Expanded puts the leap of its charge and pounce abilities off to after the frame (a queued long
/// event). In lockstep that is outside the shared tick, on a different tick for each player: it runs at once instead,
/// the way RimCoop treats the game's own queued map generation.
/// </summary>
[ForMod(ModMapFixes.GeneticsExpanded)]
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class GeneticsChargeInTickPatch {
 static bool Prefix(Action action, string textKey, Action<Exception> exceptionHandler, Action callback) {
  if (!Session.InSimulation || action == null || textKey != "chargeAbility") return true;
  try { action(); callback?.Invoke(); }
  catch (Exception e) { if (exceptionHandler != null) exceptionHandler(e); else Log.Error("[RimCoop] Genetics charge failed: " + e); }
  return false;
 }
}

// ---- Alpha Memes and Cryptoforge: the current map used instead of the event's --------------

[ForMod("vanillaexpanded.vfecryptoforge")]
[HarmonyPatch]
static class FrozenMechanoidLordOwnMap {
 // PopUpMechanoid(pos, map): the new group was made on the current map, in the simulation the first home map.
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VanillaQuestsExpandedCryptoforge.Building_FrozenMechanoid", "PopUpMechanoid");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Ldarg_2) });
}

[ForMod("sarg.alphamemes")]
[HarmonyPatch]
static class CampRaidLordOwnMap {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("AlphaMemes.CompRandomRaidSpawner", "SpawnHostileRaid");
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] {
   new CodeInstruction(OpCodes.Ldarg_0), new CodeInstruction(OpCodes.Ldfld, AccessTools.Field(typeof(ThingComp), nameof(ThingComp.parent))),
   new CodeInstruction(OpCodes.Callvirt, AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.Map))) });
}

/// <summary>The cell for a thing a funeral leaves (Alpha Memes) was checked against the walls of the first home
/// map instead of the funeral's: inside the simulation the current map is the same home map for every player.</summary>
[ForMod("sarg.alphamemes")]
[HarmonyPatch]
static class FuneralSpotRitualMap {
 static Map? ritualMap;
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("AlphaMemes.RitualStageAction_ThingEffects", "Apply", "ValidSpotForThing");
 static void Prefix(object[] __args) { if (__args.Length > 0 && __args[0] is LordJob_Ritual ritual) ritualMap = ritual.Map; }
 static Map? RitualMap() => ritualMap ?? Find.CurrentMap;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) =>
  ModMapFixes.OwnMap(instructions, () => new[] { new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(FuneralSpotRitualMap), nameof(RitualMap))) });
}

/// <summary>Watching the archery target (VFE Medieval 2) makes the bow it draws at the first draw: only computers that
/// see the archer take a thing ID, and every thing made afterwards gets a different one. The ID is given back.</summary>
[ForMod("OskarPotocki.VFE.Medieval2")]
[HarmonyPatch]
static class ArcheryBowId {
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> next = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextThingID");
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VFEMedieval.JobDriver_PlayArchery", "DrawEquipment");
 static void Prefix(out int __state) {
  __state = -1;
  if (!Session.LockstepActive || Session.InSimulation) return;
  __state = next(Find.UniqueIDsManager);
  Rand.PushState();
 }
 static void Finalizer(int __state) {
  if (__state < 0) return;
  next(Find.UniqueIDsManager) = __state;
  Rand.PopState();
 }
}
}
