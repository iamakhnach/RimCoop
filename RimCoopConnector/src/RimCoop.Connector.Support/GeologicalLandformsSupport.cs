using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// The god mode buttons of Geological Landforms in the world's Terrain tab rewrite the landform, and even the
/// hilliness, of a tile right from the window, so only on the computer that pressed. They are off in co-op; the
/// same calls made by the simulation (a quest adding a mutator to its tile) go through.
/// </summary>
[ForMod(GeologicalLandformsGodMode.PackageId)]
[HarmonyPatch]
static class GeologicalLandformsGodMode {
 internal const string PackageId = "m00nl1ght.geologicallandforms";

 static bool Prepare() => AccessTools.TypeByName("GeologicalLandforms.LandformData") != null;

 static IEnumerable<MethodBase> TargetMethods() {
  var data = AccessTools.TypeByName("GeologicalLandforms.LandformData");
  foreach (var name in new[] { "Commit", "Reset" })
   if (AccessTools.DeclaredMethod(data, name) is MethodBase method) yield return method;
  var tab = AccessTools.TypeByName("GeologicalLandforms.TerrainTabUI");
  if (tab != null && AccessTools.DeclaredMethod(tab, "CoerceTileToRequirements") is MethodBase coerce) yield return coerce;
 }

 static bool Prefix() {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  Messages.Message("RimCoop.Connector.LandformGodMode".Translate(), MessageTypeDefOf.RejectInput, false);
  return false;
 }
}
}
