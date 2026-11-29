using System;
using System.Collections.Generic;
using System.Linq;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
internal static partial class DevTools {
 internal enum AreaAction { Heal, Repair, Grow, Extinguish, Clean, Kill, Destroy }
 internal const int MaxAreaCells = 900;

 internal static string AreaLabel(AreaAction action) => CoopUi.T("Dev.Area." + action);

 internal static bool TryArea(Map map, IntVec3 first, IntVec3 second, out CellRect area) {
  area = default;
  if (!first.InBounds(map) || !second.InBounds(map)) return false;
  area = CellRect.FromLimits(first, second);
  return (long)area.Width * area.Height <= MaxAreaCells;
 }

 internal static int CountArea(AreaAction action, Map map, CellRect area) => AreaTargets(action, map, area).Count();

 internal static void RunArea(AreaAction action, Map map, CellRect area) =>
  Send("area", map, $"{action}|{area.minX}|{area.minZ}|{area.maxX}|{area.maxZ}");

 static IEnumerable<Thing> AreaTargets(AreaAction action, Map map, CellRect area) =>
  area.Cells.SelectMany(cell => cell.GetThingList(map)).Distinct().Where(thing => action switch {
   AreaAction.Heal => thing is Pawn pawn && !pawn.Dead && HealthUtility.TryGetWorstHealthCondition(pawn, out _, out _),
   AreaAction.Repair => thing is Building && thing.def.useHitPoints && thing.HitPoints < thing.MaxHitPoints,
   AreaAction.Grow => thing is Plant plant && plant.Growth < 1f,
   AreaAction.Extinguish => thing.def == ThingDefOf.Fire,
   AreaAction.Clean => thing is Filth,
   AreaAction.Kill => thing is Pawn victim && !victim.Dead,
   AreaAction.Destroy => thing.def.destroyable && thing.def.category != ThingCategory.Mote,
   _ => false
  });

 static string? ApplyArea(Intent c) {
  var map = MapOf(c);
  var parts = c.Option.Split('|');
  if (map == null || parts.Length != 5 || !Enum.TryParse(parts[0], out AreaAction action) || !Enum.IsDefined(typeof(AreaAction), action)
   || !TryCell(parts[1], parts[2], map, out var first) || !TryCell(parts[3], parts[4], map, out var second)
   || !TryArea(map, first, second, out var area)) return CoopUi.T("Dev.AreaInvalid", MaxAreaCells);

  // Resolve targets on the executing tick. Multi-cell buildings appear only once.
  var targets = AreaTargets(action, map, area).OrderBy(thing => thing.thingIDNumber).ToList();
  int affected = 0;
  foreach (var thing in targets) {
   if (thing.Destroyed || thing.MapHeld != map) continue;
   switch (action) {
    case AreaAction.Heal:
     var pawn = (Pawn)thing;
     if (pawn.Dead) continue;
     HealPawn(pawn);
     break;
    case AreaAction.Repair:
     thing.HitPoints = thing.MaxHitPoints;
     break;
    case AreaAction.Grow:
     GrowPlant((Plant)thing, map);
     break;
    case AreaAction.Extinguish:
    case AreaAction.Clean:
     thing.Destroy(DestroyMode.Vanish);
     break;
    case AreaAction.Kill:
     var victim = (Pawn)thing;
     if (victim.Dead) continue;
     victim.Kill(null);
     break;
    case AreaAction.Destroy:
     thing.Destroy(DestroyMode.Vanish);
     break;
   }
   affected++;
  }

  Tell(c, "Dev.AreaDone", AreaLabel(action), affected);
  return null;
 }

 internal static void HealPawn(Pawn pawn) {
  for (int i = 0; i < 200 && HealthUtility.TryGetWorstHealthCondition(pawn, out _, out _); i++)
   HealthUtility.FixWorstHealthCondition(pawn);
 }

 static void GrowPlant(Plant plant, Map map) {
  plant.Growth = 1f;
  map.mapDrawer.MapMeshDirty(plant.Position, MapMeshFlagDefOf.Things);
 }
}
}
