#if RIMCOOP_QA
using System;
using System.Linq;
using HarmonyLib;
using Unity.Collections;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// QA: the guest crashed natively in PathGrid.Cost (reached from TouchPathEndModeUtility.IsCornerTouchAllowed)
/// several times; the host, running the same simulation, never did. A native crash there means the path
/// grid's memory is gone: a grid of a map that was disposed. Before every corner check this guard looks at the
/// grid; if it is not alive or belongs to a map that is not in the game, it logs what it found once, with the
/// call stack, and answers "not allowed" instead of reading freed memory.
/// </summary>
[HarmonyPatch(typeof(TouchPathEndModeUtility), "IsCornerTouchAllowed_NewTemp")]
static class PathGridGuard {
 static readonly AccessTools.FieldRef<PathingContext, Map> contextMap = AccessTools.FieldRefAccess<PathingContext, Map>("map");
 static readonly AccessTools.FieldRef<PathGrid, NativeArray<int>> grid = AccessTools.FieldRefAccess<PathGrid, NativeArray<int>>("pathGrid");
 static readonly AccessTools.FieldRef<PathGrid, Map> gridMap = AccessTools.FieldRefAccess<PathGrid, Map>("map");
 static int reports;

 static bool Prefix(PathingContext __2, Thing __3, ref bool __result) {
  var pc = __2;
  if (pc == null) return true;
  var pg = pc.pathGrid;
  var map = contextMap(pc);
  bool alive = pg != null && grid(pg).IsCreated;
  bool inGame = map != null && Find.Maps.Contains(map);
  bool sameMap = pg != null && ReferenceEquals(gridMap(pg), map);
  bool sized = alive && map != null && grid(pg).Length == map.cellIndices.NumGridCells;
  if (alive && inGame && sameMap && sized) return true;
  if (reports++ < 5)
   Log.Error("[RimCoop QA PATHGRID] tick=" + Find.TickManager.TicksGame + " bad path grid: alive=" + alive + " inGame=" + inGame + " sameMap=" + sameMap + " sized=" + sized
    + " map=" + (map == null ? "null" : map.uniqueID + "/" + map.Size) + " maps=" + string.Join(",", Find.Maps.Select(m => m.uniqueID + "/" + m.Size))
    + " thing=" + __3 + " (" + __3?.def?.defName + " spawned=" + __3?.Spawned + " map=" + __3?.Map?.uniqueID + ")\n" + Environment.StackTrace);
  __result = false;
  return false;
 }
}
}
#endif
