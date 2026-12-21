#if RIMCOOP_QA
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
internal static class HaulingTrace {
 internal static bool Enabled => GenCommandLine.CommandLineArgPassed("rimcoophaultrace");
 internal static readonly HashSet<int> Stacks = new HashSet<int>();

 internal static bool Track(Thing? thing) =>
  Session.InSimulation && thing != null && Stacks.Contains(thing.thingIDNumber);

 internal static void Write(string operation, Thing thing, string detail) =>
  Log.Message($"[RimCoop QA HAUL {(Session.Hosting ? "HOST" : "CLIENT")}] " +
   $"tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} batch={ThingTrace.QaBatchId} {operation} " +
   $"stack={thing.def.defName}#{thing.thingIDNumber} {detail}");
}

[HarmonyPatch]
static class HaulChoiceTrace {
 static MethodBase? Target() => AccessTools.Method(
  AccessTools.TypeByName("PickUpAndHaul.WorkGiver_HaulToInventory"), "FindClosestThing",
  new[] { typeof(List<Thing>), typeof(IntVec3), typeof(int).MakeByRefType() });
 static bool Prepare() => HaulingTrace.Enabled && Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static void Postfix(Thing __result, IntVec3 __1) {
  if (HaulingTrace.Track(__result))
   HaulingTrace.Write("candidate", __result, $"count={__result.stackCount} from={ThingTrace.Cell(__1)}");
 }
}

[HarmonyPatch]
static class HaulUnloadTrace {
 static MethodBase? Target() => AccessTools.Method(
  AccessTools.TypeByName("PickUpAndHaul.JobDriver_UnloadYourHauledInventory"), "FirstUnloadableThing",
  new[] { typeof(Pawn), typeof(HashSet<Thing>) });
 static bool Prepare() => HaulingTrace.Enabled && Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static void Postfix(Pawn __0, ThingCount __result) {
  if (HaulingTrace.Track(__result.Thing))
   HaulingTrace.Write("unload", __result.Thing, $"count={__result.Count} pawn={__0.thingIDNumber}");
 }
}

[HarmonyPatch]
static class HaulPlaceTrace {
 static bool Prepare() => HaulingTrace.Enabled;

 static MethodBase TargetMethod() =>
  AccessTools.FirstMethod(typeof(GenPlace), method => method.Name == nameof(GenPlace.TryPlaceThing)
   && method.GetParameters().Length > 4 && method.GetParameters()[4].ParameterType == typeof(Thing).MakeByRefType());

 static void Prefix(Thing thing, out int __state) => __state = HaulingTrace.Track(thing) ? thing.stackCount : 0;

 static void Postfix(Thing thing, Thing lastResultingThing, bool __result, int __state) {
  if (!__result || __state == 0 || lastResultingThing == null) return;
  HaulingTrace.Write("place", thing,
   $"count={__state} result=#{lastResultingThing.thingIDNumber}@{ThingTrace.Cell(lastResultingThing.Position)}");
 }
}
}
#endif
