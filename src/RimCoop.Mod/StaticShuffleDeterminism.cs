using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// A few RimWorld helpers pick "a random neighbour" by shuffling a static list in place and reading it
/// in the new order. The shuffle uses the shared Rand, but it starts from whatever order the list was
/// left in by the previous call — and every game process has its own history of calls: the host's and
/// the guest's own games before the session, map previews, filth made by visual effects. So the same
/// Rand draws gave a different order on each peer. Rand stayed identical (QA could not see it), yet:
///  - blood, rubble and blast marks spilled onto different neighbour cells (FilthMaker →
///    GenAdj.AdjacentCells8WayRandomized), found by QA scenarios s-explosion, s-royalty-abilities,
///    s-anomaly-incidents and s-anomaly-abilities, and in the creature sweep as silent differences;
///    a later drop then thickened filth on one side and spawned new filth on the other: a resync;
///  - the same holds for CellFinder.TryFindRandomAdjacentCell (a random adjacent cell),
///    Toils_Ingest.TryFindAdjacentIngestionPlaceSpot (where a pawn puts food down to eat) and
///    CellFinder.TryFindRandomEdgeCellWith (map edge cells where visitors and raiders arrive);
///  - PawnBioAndNameGenerator.TryGetRandomUnusedSolidName shuffles the game's whole list of ready-made
///    names (PawnNameDatabaseSolid) in place and takes the first unused one. Every pawn the host or the
///    guest had generated before (in their own games, before the session) moved that order, so new
///    pawns got different names on each peer, and with them different relatives, backstories, traits
///    and gear (QA scenario s-royalty-abilities: thing IDs and pawn masses went apart);
///  - map generation does it too: SymbolResolver_SingleThing shuffles four rotations before it looks for a
///    place (an ancient shrine's crate landed in another cell), SymbolResolver_EdgeThing does the same for
///    things put along a wall. One object elsewhere moves every later piece of junk and plant, so a map the
///    game made during play came out different (QA: Regenerate Map With Landmark, several maps in a row).
/// While the shared simulation runs, each list is put back into the game's original order right before
/// the method shuffles it, so the result depends on the shared Rand only. A shuffle of a fixed order is
/// as random as the vanilla one; single player is not touched.
/// </summary>
[HarmonyPatch]
static class StaticShuffleDeterminism {
 static readonly FieldInfo adjRandomOrder = AccessTools.Field(typeof(GenAdj), "adjRandomOrderList");
 static readonly FieldInfo cardinalIndices = AccessTools.Field(typeof(CellFinder), "cardinalIndices");
 static readonly FieldInfo adjacentIndices = AccessTools.Field(typeof(CellFinder), "adjacentIndices");
 static readonly FieldInfo mapEdgeCells = AccessTools.Field(typeof(CellFinder), "mapEdgeCells");
 static readonly FieldInfo mapSingleEdgeCellsSize = AccessTools.Field(typeof(CellFinder), "mapSingleEdgeCellsSize");
 static readonly FieldInfo ingestCardinals = AccessTools.Field(typeof(Toils_Ingest), "cardinals");
 static readonly FieldInfo ingestDiagonals = AccessTools.Field(typeof(Toils_Ingest), "diagonals");
 static readonly System.Type singleThing = AccessTools.TypeByName("RimWorld.BaseGen.SymbolResolver_SingleThing");
 static readonly System.Type edgeThing = AccessTools.TypeByName("RimWorld.BaseGen.SymbolResolver_EdgeThing");
 static readonly FieldInfo singleThingRotations = AccessTools.Field(singleThing, "tmpRotations");
 static readonly FieldInfo edgeThingRotations = AccessTools.Field(edgeThing, "randomRotations");

 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(GenAdj), nameof(GenAdj.AdjacentCells8WayRandomized));
  foreach (var m in AccessTools.GetDeclaredMethods(typeof(CellFinder)))
   if (m.Name == nameof(CellFinder.TryFindRandomAdjacentCell) || m.Name == nameof(CellFinder.TryFindRandomEdgeCellWith)) yield return m;
  yield return AccessTools.Method(typeof(Toils_Ingest), nameof(Toils_Ingest.TryFindAdjacentIngestionPlaceSpot));
  yield return AccessTools.Method(typeof(PawnBioAndNameGenerator), "TryGetRandomUnusedSolidName");
  // Only the overload that shuffles: it then calls the other one while walking the shuffled rotations.
  foreach (var m in AccessTools.GetDeclaredMethods(singleThing))
   if (m.Name == "FindBestSpawnCellForNonItem" && m.GetParameters()[2].ParameterType == typeof(Rot4?).MakeByRefType()) yield return m;
  yield return AccessTools.Method(edgeThing, "Resolve");
 }

 static void Prefix(MethodBase __originalMethod, object __instance) {
  if (!Session.InSimulation) return;
  switch (__originalMethod.Name) {
   case nameof(GenAdj.AdjacentCells8WayRandomized):
    Reset(adjRandomOrder, GenAdj.AdjacentCells);
    break;
   case nameof(CellFinder.TryFindRandomAdjacentCell):
    Reset(cardinalIndices, new[] { 0, 1, 2, 3 });
    Reset(adjacentIndices, new[] { 0, 1, 2, 3, 4, 5, 6, 7 });
    break;
   case nameof(CellFinder.TryFindRandomEdgeCellWith):
    // Both caches are rebuilt from CellRect.EdgeCells (a fixed order) when they look stale.
    mapEdgeCells.SetValue(null, null);
    mapSingleEdgeCellsSize.SetValue(null, IntVec3.Invalid);
    break;
   case "FindBestSpawnCellForNonItem":
    if (singleThingRotations.GetValue(null) is Rot4[] rotations)
     new[] { Rot4.North, Rot4.South, Rot4.West, Rot4.East }.CopyTo(rotations, 0);
    break;
   case "Resolve":
    if (edgeThingRotations.GetValue(__instance) is List<int> edge) { edge.Clear(); edge.AddRange(new[] { 0, 1, 2, 3 }); }
    break;
   case "TryGetRandomUnusedSolidName":
    ResetSolidNames();
    break;
   case nameof(Toils_Ingest.TryFindAdjacentIngestionPlaceSpot):
    Reset(ingestCardinals, GenAdj.CardinalDirections);
    Reset(ingestDiagonals, GenAdj.DiagonalDirections);
    break;
  }
 }

 static readonly FieldInfo solidNames = AccessTools.Field(typeof(PawnNameDatabaseSolid), "solidNames");
 static readonly Dictionary<GenderPossibility, NameTriple[]> solidOrder = new Dictionary<GenderPossibility, NameTriple[]>();

 /// <summary>Each list of ready-made names in one fixed order: by first name, nickname and last name.</summary>
 static void ResetSolidNames() {
  if (solidNames.GetValue(null) is not Dictionary<GenderPossibility, List<NameTriple>> lists) return;
  foreach (var pair in lists) {
   var list = pair.Value;
   if (list == null) continue;
   if (!solidOrder.TryGetValue(pair.Key, out var order) || order.Length != list.Count) {
    order = list.OrderBy(n => n.First, System.StringComparer.Ordinal).ThenBy(n => n.Nick, System.StringComparer.Ordinal)
     .ThenBy(n => n.Last, System.StringComparer.Ordinal).ToArray();
    solidOrder[pair.Key] = order;
   }
   list.Clear();
   list.AddRange(order);
  }
 }

 static void Reset<T>(FieldInfo field, T[] canonical) {
  if (field.GetValue(null) is not List<T> list) return;   // not made yet: the game fills it in order
  list.Clear();
  list.AddRange(canonical);
 }
}

/// <summary>
/// Zone.Cells shuffles a zone's cells once, the first time anything asks for them, and the save does not keep
/// the fact that it did: after a checkpoint every peer shuffled its stockpiles again, at its own moment (often
/// from drawing or a window) and so with its own Rand. The store cell search stops early in that list, so a
/// hauler carried the same thing to another cell on the host and on a guest. In a session the list stays in the
/// order it was loaded and edited in, which is the same for everyone.
/// </summary>
[HarmonyPatch(typeof(Zone), nameof(Zone.Cells), MethodType.Getter)]
static class ZoneCellOrderDeterminism {
 static readonly FieldInfo? shuffled = AccessTools.Field(typeof(Zone), "cellsShuffled");

 static bool Prepare() {
  if (shuffled == null) Log.Warning("[RimCoop] Zone.cellsShuffled was not found; zone cell order may differ between players.");
  return shuffled != null;
 }

 static void Prefix(Zone __instance) {
  if (Session.InCoopSession) shuffled!.SetValue(__instance, true);
 }
}
}
