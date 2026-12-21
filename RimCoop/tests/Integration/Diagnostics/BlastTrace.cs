#if RIMCOOP_QA
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
internal static class BlastTrace {
 internal static bool Enabled => GenCommandLine.CommandLineArgPassed("rimcooprooftrace");
 internal static Map? Map;
 internal static IntVec3 Center;
 internal static string Rubble = "";

 internal static bool IsTestCell(IntVec3 cell) =>
  System.Math.Abs(cell.x - Center.x) <= 1 && System.Math.Abs(cell.z - Center.z) <= 1;

 internal static void Write(string detail) {
  Log.Message($"[RimCoop QA BLAST {(Session.Hosting ? "HOST" : "CLIENT")}] " +
   $"tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} batch={ThingTrace.QaBatchId} {detail}");
 }
}

[HarmonyPatch(typeof(DamageWorker), "ExplosionDamageThing")]
static class BlastDamageTrace {
 static bool Prepare() => BlastTrace.Enabled;

 static void Prefix(Explosion explosion, Thing t, IntVec3 cell) {
  if (!Session.InSimulation || BlastTrace.Map == null || explosion.Map != BlastTrace.Map ||
      explosion.Position != BlastTrace.Center) return;
  BlastTrace.Write($"explosion={explosion.thingIDNumber} cell={ThingTrace.Cell(cell)} target={t.def.defName}#{t.thingIDNumber}");
 }
}

[HarmonyPatch(typeof(RoofCollapseBufferResolver), "CollapseRoofsMarkedToCollapse")]
static class BlastRoofTrace {
 static void Prefix(Map ___map, out bool __state) {
  __state = false;
  if (!Session.InSimulation || BlastTrace.Map != ___map) return;
  var queue = ___map.roofCollapseBuffer.CellsMarkedToCollapse;
  __state = queue.Any(BlastTrace.IsTestCell);
  if (__state && BlastTrace.Enabled)
   BlastTrace.Write("roofQueue=" + string.Join(";", queue.Select(ThingTrace.Cell)));
 }

 static void Postfix(Map ___map, bool __state) {
  if (!__state) return;
  var rubble = GenRadial.RadialCellsAround(BlastTrace.Center, 1.5f, true)
   .SelectMany(cell => cell.GetThingList(___map))
   .OfType<Filth>().Where(f => f.def.defName == "Filth_RubbleRock").OrderBy(f => f.thingIDNumber);
  BlastTrace.Rubble = string.Join(";", rubble.Select(f => $"{f.thingIDNumber}@{ThingTrace.Cell(f.Position)}x{f.thickness}"));
  if (BlastTrace.Enabled) BlastTrace.Write("rubble=" + BlastTrace.Rubble);
 }
}
}
#endif
