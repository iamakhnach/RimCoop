#if RIMCOOP_QA
using HarmonyLib;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// -rimcoopjobtrace: every job a pawn starts or ends inside the shared simulation is logged on host and
/// guest: "[RimCoop QA JOB HOST|CLIENT] tick=… pawn=… start=JobDef giver=ThinkNode target=x,z r=…"
/// and "… end=JobDef cond=…". r is Rand's iteration counter at that moment. The first line that differs
/// between the two logs is the first decision the peers made differently.
/// </summary>
static class JobTrace {
 internal static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopjobtrace");
 static readonly AccessTools.FieldRef<Pawn_JobTracker, Pawn> pawnRef = AccessTools.FieldRefAccess<Pawn_JobTracker, Pawn>("pawn");
 static readonly System.Reflection.FieldInfo? iterations = AccessTools.Field(typeof(Rand), "iterations");

 internal static void Write(Pawn_JobTracker tracker, string what) {
  var pawn = pawnRef(tracker);
  if (pawn == null || !QaScenarios.TracePawn(pawn.thingIDNumber)) return;
  object? r = iterations?.GetValue(null);
  Log.Message("[RimCoop QA JOB " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " pawn=" + pawn.thingIDNumber
   + " at=" + pawn.Position.x + "," + pawn.Position.z + " " + what + " r=" + r);
 }
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob))]
static class JobTraceStart {
 static void Prefix(Pawn_JobTracker __instance, Job newJob, JobCondition lastJobEndCondition, ThinkNode jobGiver, bool fromQueue) {
  if (!JobTrace.on || !Session.InSimulation || newJob == null) return;
  var t = newJob.targetA;
  JobTrace.Write(__instance, "start=" + newJob.def.defName + " giver=" + (jobGiver?.GetType().Name ?? (fromQueue ? "queue" : "-"))
   + " target=" + (t.IsValid ? t.Cell.x + "," + t.Cell.z : "-") + " lastEnd=" + lastJobEndCondition + " expiry=" + newJob.expiryInterval);
 }
}

[HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob))]
static class JobTraceEnd {
 static void Prefix(Pawn_JobTracker __instance, JobCondition condition) {
  if (!JobTrace.on || !Session.InSimulation) return;
  JobTrace.Write(__instance, "end=" + (__instance.curJob?.def.defName ?? "-") + " cond=" + condition);
 }
}
}
#endif
