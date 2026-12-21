using System;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// The "teleport to …" menu option of Vanilla Expanded Framework's door teleporter starts the job itself
/// (Pawn_JobTracker.StartJob), which only happened for the player who clicked. In co-op the same jobs are given as
/// orders (TryTakeOrderedJob), which RimCoop sends to every computer.
/// </summary>
[ForMod(ClockFixes.VanillaExpanded)]
[HarmonyPatch]
static class DoorTeleporterOrderPatch {
 static MethodBase? Target => AccessTools.TypeByName("VEF.Buildings.DoorTeleporter")?.GetNestedTypes(AccessTools.all)
  .Where(t => AccessTools.Field(t, "doorTeleporter") != null)
  .SelectMany(t => AccessTools.GetDeclaredMethods(t))
  .FirstOrDefault(m => m.Name.StartsWith("<GetFloatMenuOptions>", StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetParameters().Length == 0);
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(object __instance) {
  if (!MpApi.MpBridge.Capturing) return true;
  var fields = __instance.GetType().GetFields(AccessTools.all);
  var destination = AccessTools.Field(__instance.GetType(), "doorTeleporter").GetValue(__instance) as Thing;
  var outer = fields.Select(f => f.GetValue(__instance)).FirstOrDefault(v => v != null && AccessTools.Field(v.GetType(), "selPawn") != null);
  var door = outer == null ? null : AccessTools.Field(outer.GetType(), "<>4__this")?.GetValue(outer) as Thing;
  var pawn = outer == null ? null : AccessTools.Field(outer.GetType(), "selPawn").GetValue(outer) as Pawn;
  var def = DefDatabase<JobDef>.GetNamedSilentFail("VEF_UseDoorTeleporter");
  if (destination == null || door == null || pawn?.Map == null || def == null) return true;
  Job Use() { var job = JobMaker.MakeJob(def, door); job.globalTarget = destination; return job; }
  // Those following the pawn go through with them, as in the mod's own action.
  var followers = pawn.Map.mapPawns.AllPawnsSpawned.Where(p => p.CurJobDef == JobDefOf.FollowClose && p.CurJob.targetA.Pawn == pawn).ToList();
  pawn.jobs.TryTakeOrderedJob(Use(), JobTag.Misc);
  foreach (var follower in followers) follower.jobs.TryTakeOrderedJob(Use(), JobTag.Misc);
  return false;
 }
}
}
