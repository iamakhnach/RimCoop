using System;
using System.Reflection;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Combat Extended artillery aims in up to two steps (a place on the world, then a cell of the map there) with every
/// selected mortar at once, and asks before shelling a friend. All of that stays with the player who aims; the order each
/// mortar gets at the end of it is what every computer receives.
/// </summary>
internal static class CombatExtendedArtillery {
 internal static MethodInfo? Attack => AccessTools.TypeByName("CombatExtended.Building_TurretGunCE") is Type t ? AccessTools.DeclaredMethod(t, "TryAttackWorldTarget") : null;

 internal static void Register() {
  var command = AccessTools.TypeByName("CombatExtended.Command_ArtilleryTarget");
  if (command == null || Attack == null) { Log.Warning("[RimCoop] Combat Extended has changed: artillery orders are not synchronized."); return; }
  GizmoInput.LocalOnly.Add(command);
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(CombatExtendedArtillery), nameof(Order)));
 }

 internal static bool Capture(Thing turret, GlobalTargetInfo target, LocalTargetInfo local) {
  if (!MpApi.MpBridge.Capturing) return true;
  // The cell of the second step is written into the world target beside its world object.
  Order(turret, WorldTargets.Encode(target), target.HasWorldObject || !target.HasThing ? target.Map : null, target.Cell, local);
  return false;
 }

 static void Order(Thing turret, string world, Map? map, IntVec3 cell, LocalTargetInfo local) {
  if (turret == null || !turret.Spawned || !WorldTargets.TryDecode(world, out var target)) return;
  if (map != null) {
   object boxed = target;
   AccessTools.Field(typeof(GlobalTargetInfo), "mapInt").SetValue(boxed, map);
   AccessTools.Field(typeof(GlobalTargetInfo), "tileInt").SetValue(boxed, map.Tile);
   AccessTools.Field(typeof(GlobalTargetInfo), "cellInt").SetValue(boxed, cell);
   target = (GlobalTargetInfo)boxed;
  }
  Attack!.Invoke(turret, new object[] { target, local });
 }
}

[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedArtilleryPatch {
 static bool Prepare() => CombatExtendedArtillery.Attack != null;
 static MethodBase TargetMethod() => CombatExtendedArtillery.Attack!;
 static bool Prefix(Thing __instance, GlobalTargetInfo __0, LocalTargetInfo __1, ref bool __result) {
  if (CombatExtendedArtillery.Capture(__instance, __0, __1)) return true;
  __result = true;
  return false;
 }
}
}
