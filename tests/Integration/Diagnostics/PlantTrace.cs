#if RIMCOOP_QA
using System;
using System.Globalization;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>Records the actual spawn check without rerunning ecology queries.</summary>
[HarmonyPatch(typeof(WildPlantSpawner), nameof(WildPlantSpawner.CheckSpawnWildPlantAt))]
static class PlantTrace {
 internal static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopplanttrace");
 internal static bool FixtureCheck;
 static readonly int FirstTick = ReadTick("rimcoopplantfrom", 0);
 static readonly int LastTick = ReadTick("rimcoopplantto", int.MaxValue);
 static readonly AccessTools.FieldRef<WildPlantSpawner, Map> mapRef = AccessTools.FieldRefAccess<WildPlantSpawner, Map>("map");
 static readonly AccessTools.FieldRef<WildPlantSpawner, int> cycleRef = AccessTools.FieldRefAccess<WildPlantSpawner, int>("cycleIndex");

 static int ReadTick(string name, int fallback) =>
  GenCommandLine.TryGetCommandLineArg(name, out string value) &&
  int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int tick) ? tick : fallback;

 static string Describe(Thing? thing) => thing == null ? "-" : thing.def.defName + "#" + thing.thingIDNumber;

 [HarmonyPriority(Priority.First)]
 static void Prefix(WildPlantSpawner __instance, IntVec3 c, float plantDensityFactor, float wholeMapNumDesiredPlants, out string? __state) {
  __state = null;
  if ((!on && !FixtureCheck) || !Session.InSimulation) return;
  int tick = Find.TickManager.TicksGame;
  if (!FixtureCheck && (tick < FirstTick || tick > LastTick)) return;

  var map = mapRef(__instance);
  __state = FormattableString.Invariant(
   $"tick={tick} checkpoint={Session.QaCheckpointRevision} batch={ThingTrace.QaBatchId} map={map.uniqueID} cell={ThingTrace.Cell(c)} cursor={cycleRef(__instance)} rngBefore={ThingTrace.RandState()}") +
   FormattableString.Invariant(
    $" density={plantDensityFactor:R} desired={wholeMapNumDesiredPlants:R} fert={map.fertilityGrid.FertilityAt(c):R} snow={map.snowGrid.GetDepth(c):R}") +
   $" roof={map.roofGrid.RoofAt(c)?.defName ?? "-"} terrain={c.GetTerrain(map)?.defName ?? "-"}" +
   $" plantBefore={Describe(c.GetPlant(map))} coverBefore={Describe(c.GetCover(map))} edifice={Describe(c.GetEdifice(map))}";
 }

 [HarmonyPriority(Priority.Last)]
 static void Postfix(WildPlantSpawner __instance, IntVec3 c, bool __result, string? __state) {
  if (__state == null) return;
  string rngAfter = ThingTrace.RandState();
  string plantAfter = Describe(c.GetPlant(mapRef(__instance)));
  Log.Message("[RimCoop QA PLANT " + (Session.Hosting ? "HOST" : "CLIENT") + "] " + __state +
   $" ok={(__result ? 1 : 0)} plantAfter={plantAfter} rngAfter={rngAfter}");
 }
}
}
#endif
