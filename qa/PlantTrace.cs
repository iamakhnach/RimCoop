#if RIMCOOP_QA
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// -rimcoopplanttrace: every cell the wild plant spawner tries inside the shared simulation is logged on
/// host and guest with what decided it: "[RimCoop QA PLANT HOST|CLIENT] tick=… cell=x,z ok=0|1 new=Def
/// fert=… snow=… sand=… roof=… plant=… cover=… edifice=… cave=… grow=Def,Def sat=0|1".
/// QA run 20261027-195536 showed the guest spawning a wild plant where the host did not (tick 9198);
/// the first line that differs names the input the peers disagreed on. The inputs are read after the
/// call, under a pushed Rand state, so the trace never changes what the game draws.
/// </summary>
[HarmonyPatch(typeof(WildPlantSpawner), nameof(WildPlantSpawner.CheckSpawnWildPlantAt))]
static class PlantTrace {
 internal static readonly bool on = GenCommandLine.CommandLineArgPassed("rimcoopplanttrace");
 static readonly AccessTools.FieldRef<WildPlantSpawner, Map> mapRef = AccessTools.FieldRefAccess<WildPlantSpawner, Map>("map");
 static readonly System.Reflection.MethodInfo canGrow = AccessTools.Method(typeof(WildPlantSpawner), "CalculatePlantsWhichCanGrowAt");
 static readonly System.Reflection.MethodInfo saturated = AccessTools.Method(typeof(WildPlantSpawner), "SaturatedAt");
 static readonly System.Reflection.MethodInfo caveRoof = AccessTools.Method(typeof(WildPlantSpawner), "GoodRoofForCavePlant");

 static void Prefix(WildPlantSpawner __instance, IntVec3 c, out Thing? __state) {
  __state = null;
  if (!on || !Session.InSimulation) return;
  __state = c.GetPlant(mapRef(__instance));
 }

 static void Postfix(WildPlantSpawner __instance, IntVec3 c, float plantDensityFactor, float wholeMapNumDesiredPlants, bool __result, Thing? __state) {
  if (!on || !Session.InSimulation) return;
  var map = mapRef(__instance);
  Rand.PushState();
  try {
   var now = c.GetPlant(map);
   string grow = "?", sat = "?", cave = "?";
   try {
    bool cavePlants = (bool)caveRoof.Invoke(__instance, new object[] { c });
    cave = cavePlants ? "1" : "0";
    var list = new List<ThingDef>();
    canGrow.Invoke(__instance, new object[] { c, list, cavePlants, plantDensityFactor });
    grow = string.Join(",", list.Select(d => d.defName));
    sat = (bool)saturated.Invoke(__instance, new object[] { c, plantDensityFactor, cavePlants, wholeMapNumDesiredPlants }) ? "1" : "0";
   } catch (System.Exception e) { grow = "ERR:" + e.GetType().Name; }
   Log.Message("[RimCoop QA PLANT " + (Session.Hosting ? "HOST" : "CLIENT") + "] tick=" + Find.TickManager.TicksGame + " cell=" + c.x + "," + c.z
    + " ok=" + (__result ? 1 : 0) + " new=" + (now != null && now != __state ? now.def.defName : "-")
    + " density=" + plantDensityFactor.ToString("R") + " desired=" + wholeMapNumDesiredPlants.ToString("R")
    + " fert=" + map.fertilityGrid.FertilityAt(c).ToString("R") + " snow=" + map.snowGrid.GetDepth(c).ToString("R")
    + " sand=" + (PlantUtility.SandAllowsPlanting(c, map) ? 1 : 0) + " snowok=" + (PlantUtility.SnowAllowsPlanting(c, map) ? 1 : 0)
    + " roof=" + (c.Roofed(map) ? 1 : 0) + " terrain=" + (c.GetTerrain(map)?.defName ?? "-")
    + " plant=" + (__state?.def.defName ?? "-") + " cover=" + (c.GetCover(map)?.def.defName ?? "-") + " edifice=" + (c.GetEdifice(map)?.def.defName ?? "-")
    + " cave=" + cave + " grow=" + grow + " sat=" + sat);
  } finally { Rand.PopState(); }
 }
}
}
#endif
