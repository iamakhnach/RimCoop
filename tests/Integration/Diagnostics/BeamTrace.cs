#if RIMCOOP_QA
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
internal static class BeamTrace {
 internal static int Shooter;
 internal static int Hits;
 internal static bool MovedTarget;
 internal static IntVec3 InitialTarget;

 internal static bool IsTestShot(Verb_ShootBeam verb) =>
  Session.InSimulation && Shooter != 0 && verb.Caster?.thingIDNumber == Shooter;

 internal static void Write(string detail) {
  Log.Message($"[RimCoop QA BEAM {(Session.Hosting ? "HOST" : "CLIENT")}] " +
   $"tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} batch={ThingTrace.QaBatchId} caster={Shooter} {detail}");
 }
}

[HarmonyPatch(typeof(Verb_ShootBeam), "TryGetHitCell")]
static class BeamAimTrace {
 static void Postfix(Verb_ShootBeam __instance, IntVec3 source, IntVec3 targetCell, IntVec3 hitCell, bool __result) {
  if (!BeamTrace.IsTestShot(__instance)) return;
  BeamTrace.Write($"source={ThingTrace.Cell(source)} aim={ThingTrace.Cell(targetCell)} " +
   $"resolved={ThingTrace.Cell(hitCell)} valid={__result}");
 }
}

[HarmonyPatch(typeof(Verb_ShootBeam), "HitCell")]
static class BeamHitTrace {
 static void Prefix(Verb_ShootBeam __instance, IntVec3 cell, IntVec3 sourceCell) {
  if (!BeamTrace.IsTestShot(__instance)) return;
  BeamTrace.Hits++;
  var target = __instance.CurrentTarget;
  BeamTrace.MovedTarget |= target.Cell != BeamTrace.InitialTarget;
  BeamTrace.Write($"hit={ThingTrace.Cell(cell)} source={ThingTrace.Cell(sourceCell)} " +
   $"target={ThingTrace.Target(target)} rng={ThingTrace.RandState()}");
 }
}
}
#endif
