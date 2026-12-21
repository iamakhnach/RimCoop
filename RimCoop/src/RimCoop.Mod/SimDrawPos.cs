using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// A crawling, bleeding pawn leaves blood smears by distance from where it left the last one, measured with
/// pawn.DrawPos. DrawPos is the drawn position: PawnTweener smooths it per frame with RealTime.deltaTime, so
/// each computer saw a different distance and dropped smears at different moments (Filth_BloodSmear 5 on the host,
/// 4 on the guest). Every smear is a thing with an ID, so the thing ID counters drifted too, and the next animal
/// that wandered in had another ID on each computer. Inside the shared simulation these two methods use the
/// position from the pawn's path instead: the same on every peer, at every frame rate.
/// </summary>
internal static class SimDrawPos {
 internal static Vector3 Of(Thing thing) {
  if (!Session.InSimulation || !(thing is Pawn pawn) || !pawn.Spawned || pawn.pather == null) return thing.DrawPos;
  float moved = pawn.pather.Moving ? pawn.pather.MovePercentage : 0f;
  var at = pawn.Position.ToVector3Shifted();
  return (pawn.pather.Moving ? pawn.pather.nextCell.ToVector3Shifted() * moved + at * (1f - moved) : at).WithY(pawn.def.Altitude);
 }

 static readonly MethodInfo drawPos = AccessTools.PropertyGetter(typeof(Thing), nameof(Thing.DrawPos));
 static readonly MethodInfo replacement = AccessTools.Method(typeof(SimDrawPos), nameof(Of));

 internal static IEnumerable<CodeInstruction> Replace(IEnumerable<CodeInstruction> code) {
  int replaced = 0;
  foreach (var ins in code) {
   if ((ins.opcode == OpCodes.Callvirt || ins.opcode == OpCodes.Call) && ins.operand is MethodInfo m && m.Name == "get_DrawPos" && typeof(Thing).IsAssignableFrom(m.DeclaringType)) {
    replaced++;
    yield return new CodeInstruction(OpCodes.Call, replacement).WithLabels(ins.labels).WithBlocks(ins.blocks);
    continue;
   }
   yield return ins;
  }
  if (replaced == 0) Log.Warning("[RimCoop] Blood smear position patch found no DrawPos call; RimWorld may have changed.");
 }
}

[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.HealthTickInterval))]
static class SmearDistancePatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}

[HarmonyPatch(typeof(Pawn_HealthTracker), nameof(Pawn_HealthTracker.DropBloodSmear))]
static class SmearDropPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}
}

namespace RimCoop {
// A shot starts at the caster's DrawPos (with the lean around cover and the recoil jitter, both advanced per
// frame), and the projectile's flight time follows from that start: a shot could land a tick apart on two
// computers. The same applies to abilities that launch or spray projectiles.
[HarmonyPatch(typeof(Verb_LaunchProjectile), "TryCastShot")]
static class ShotOriginPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}

[HarmonyPatch(typeof(Verb_ArcSprayProjectile), "HitCell")]
static class ArcSprayOriginPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}

[HarmonyPatch(typeof(RimWorld.CompAbilityEffect_LaunchProjectile), "LaunchProjectile")]
static class AbilityProjectileOriginPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}

[HarmonyPatch(typeof(RimWorld.CompAbilityEffect_SprayLiquid), nameof(RimWorld.CompAbilityEffect_SprayLiquid.Apply))]
static class SprayLiquidOriginPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}

// A target given as a pawn is aimed at through LocalTargetInfo.CenterVector3, which returns the pawn's DrawPos.
// A beam (Verb_ShootBeam) builds its path and decides on the first shot from it, so with a moving target the
// host fired and the guest did not (QA run 20261205-181023: Rand use split at tick 93631 on a beam shot).
// Everything in the simulation that aims at a target by its center now gets the position from the path.
[HarmonyPatch(typeof(LocalTargetInfo), nameof(LocalTargetInfo.CenterVector3), MethodType.Getter)]
static class TargetCenterPatch {
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) => SimDrawPos.Replace(code);
}
}
