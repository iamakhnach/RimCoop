using System.Reflection;
using HarmonyLib;

namespace RimCoop {
/// <summary>
/// Vehicle Framework keeps the list of a map's edge cells and shuffles that same list again for every arrival. The
/// order then depends on how often this computer has shuffled it since the game was started, and a guest that just
/// joined picks another cell from the same random numbers. The list is now built anew before every shuffle.
/// </summary>
[ForMod(ModMapFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleEdgeCellsPatch {
 static MethodBase? Target => AccessTools.TypeByName("Vehicles.CellFinderExtended") is System.Type t ? AccessTools.DeclaredMethod(t, "CacheAndShuffleMapEdgeCells") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(MethodBase __originalMethod) {
  if (Session.LockstepActive) AccessTools.Field(__originalMethod.DeclaringType, "mapEdgeCells").SetValue(null, null);
 }
}
}
