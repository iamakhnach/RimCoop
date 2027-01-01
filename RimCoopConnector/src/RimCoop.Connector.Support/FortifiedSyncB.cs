using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Fortified, the mechs and the workshop: what its own Multiplayer API calls do not cover.
///  - the clothes policy of a mech, chosen by right-clicking its button, started the job on one computer only;
///  - the reach of a command relay was worked out only while the relay was drawn, an overseer's cached reach and bandwidth could be filled by looking at it;
///  - asking a work table for a job from the interface suspended bills with demands on the surroundings;
///  - asking for a drone's job from the interface changed the author of an unfinished thing;
///  - the patches of covert operations were not put back until long after a game was loaded;
/// </summary>
internal static class FortifiedSyncB {
 internal static bool Looking => Session.LockstepActive && !Session.InSimulation;

 internal static void Register() {
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(FortifiedSyncB), nameof(SetOutfit)));
 }

 internal static MethodInfo? Optimize => AccessTools.TypeByName("Fortified.HumanlikeMechApparelUtility") is Type t ? AccessTools.Method(t, "TryOptimizeApparel") : null;

 /// <summary>What an option of the mech's clothes menu does, for every computer.</summary>
 internal static void SetOutfit(Pawn pawn, int policy) {
  if (pawn?.outfits == null || !pawn.Spawned || pawn.Faction != Faction.OfPlayer) return;
  var chosen = Current.Game.outfitDatabase.AllOutfits.FirstOrDefault(p => p.id == policy);
  if (chosen == null) return;
  pawn.outfits.CurrentApparelPolicy = chosen;
  Optimize?.Invoke(null, new object[] { pawn });
 }
}


[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedMechOutfitMenuPatch {
 static Type? Command => AccessTools.TypeByName("Fortified.Command_SelectApparelOutfit");
 static MethodBase? Target => Command is Type t ? AccessTools.PropertyGetter(t, "RightClickFloatMenuOptions") : null;
 static bool Prepare() => Target != null && FortifiedSyncB.Optimize != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(object __instance, ref IEnumerable<FloatMenuOption> __result) {
  if (!Session.LockstepActive || AccessTools.Field(__instance.GetType(), "outfitSource")?.GetValue(__instance) is not Pawn_OutfitTracker source) return;
  var pawn = source.pawn;
  __result = Current.Game.outfitDatabase.AllOutfits.Select(p => { int id = p.id; return new FloatMenuOption(p.label, () => FortifiedSyncB.SetOutfit(pawn, id)); }).ToList();
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedMechOutfitTrackerPatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.CompMechApparel", "PostSpawnSetup");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(ThingComp __instance) {
  if (__instance.parent is Pawn pawn) pawn.outfits ??= new Pawn_OutfitTracker(pawn);
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedRelayRadiusPatch {
 static Type? Comp => AccessTools.TypeByName("Fortified.CompCommandRelay");
 static MethodBase? Target => Comp is Type t ? AccessTools.PropertyGetter(t, "SquaredDistance") : null;
 static MethodInfo? Update => Comp is Type t ? AccessTools.DeclaredMethod(t, "UpdateCurrentRadius") : null;
 static bool Prepare() => Target != null && Update != null;
 static MethodBase TargetMethod() => Target!;
 static MethodInfo? update;
 static void Prefix(ThingComp __instance) {
  if (!Session.LockstepActive || __instance.parent is not Pawn pawn || pawn.MapHeld == null || MechanitorUtility.GetOverseer(pawn) == null) return;
  (update ??= Update!).Invoke(__instance, null);
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedOverseerCachePatch {
 static IEnumerable<MethodBase> Getters() {
  if (AccessTools.TypeByName("Fortified.CompOverseer") is not Type t) yield break;
  foreach (var name in new[] { "CurrentCommandRange", "CurrentBandwidth" })
   if (AccessTools.PropertyGetter(t, name) is MethodInfo getter) yield return getter;
 }
 static bool Prepare() => Getters().Any();
 static IEnumerable<MethodBase> TargetMethods() => Getters();
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "cachedCommandRange", "cachedBandwidth");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedBillSuspendPatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.EnvironmentalBillGate", "Suspend");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix() => !FortifiedSyncB.Looking;
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedBillCachePatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.EnvironmentalBillGate", "CacheFor");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(MethodBase __originalMethod, ref object? __result) {
  if (!FortifiedSyncB.Looking) return true;
  __result = Activator.CreateInstance(((MethodInfo)__originalMethod).ReturnType, true);
  return false;
 }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedDroneUnfinishedPatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.Patch_DroneUnfinishedWork", "Restore");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(ref Job? __1) { if (FortifiedSyncB.Looking) __1 = null; }
}

[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedCovertOpsPatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.FFF_IntelProcessor", "FinalizeInit");
 static MethodInfo? Refresh => AccessTools.TypeByName("Fortified.FFF_IntelProcessor") is Type t ? AccessTools.DeclaredMethod(t, "RefreshActiveState") : null;
 static bool Prepare() => Target != null && Refresh != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(GameComponent __instance) => Refresh?.Invoke(__instance, null);
}
}
