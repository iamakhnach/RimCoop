using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// A region's hash code is made from its ID, and region IDs come from a static counter (Region.nextId) that
/// RimWorld never resets: it keeps counting over every map the process ever built — the host's and the
/// guest's own games before the session, map previews, earlier loads. So the same region had a different
/// ID on each peer (QA filth trace: region 1173 on the host, 235 on the guest), and every HashSet of regions
/// was walked in a different order: region path costs (RegionCostCalculator.Init), temperature equalizing
/// through doors (GenTemperature.EqualizeTemperaturesThroughBuilding), room assembly
/// (RegionAndRoomUpdater) and prison breaks. Ties and float sums then came out differently.
///
/// The counter is set back to 1 whenever a game is loaded or started. Every peer of a session loads the
/// same checkpoint (the host reloads it too), builds the regions in the same order and so gives them the
/// same IDs; later rebuilds happen at the same ticks inside the shared simulation.
/// </summary>
[HarmonyPatch]
static class RegionIdDeterminism {
 static readonly AccessTools.FieldRef<int> nextId = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(Region), "nextId"));

 static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Game), nameof(Game.LoadGame));
  yield return AccessTools.Method(typeof(Game), nameof(Game.InitNewGame));
 }

 static void Prefix() => nextId() = 1;
}
}
