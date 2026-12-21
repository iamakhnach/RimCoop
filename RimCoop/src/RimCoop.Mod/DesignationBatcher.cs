using System.Collections.Generic;
using RimCoop.Core;

namespace RimCoop {
/// <summary>
/// Collects the per-cell designations and placements a drag produces during one frame and sends
/// them as a few grouped commands. One network frame per cell overflowed the peer queue and
/// disconnected the guest on any larger drag (mining a vein, cutting a forest, a wall).
/// </summary>
internal static class DesignationBatcher {
 sealed class Group {
  public ActionKind Action;
  public string Map = "", Def = "", Stuff = "";
  public int Value;
  public readonly List<BatchTarget> Targets = new List<BatchTarget>();
  public readonly HashSet<long> Seen = new HashSet<long>();
 }

 static readonly List<Group> groups = new List<Group>();

 internal static void Designate(string map, ColonyTask task, BatchTarget target) => Add(ActionKind.DesignateMany, map, (int)task, "", "", target);

 /// <summary>A single mark set or removed by its own def (the animal tables, any removal by the player).</summary>
 internal static void Mark(string map, ColonyTask task, string def, BatchTarget target) => Add(ActionKind.DesignateMany, map, (int)task, def, "", target);

 internal static void Build(string map, string def, string stuff, int rotation, int x, int z) => Add(ActionKind.BuildMany, map, rotation, def, stuff, new BatchTarget { X = x, Z = z });

 static void Add(ActionKind action, string map, int value, string def, string stuff, BatchTarget target) {
  long key = target.IsThing ? -target.Thing : ((long)target.X << 20) | (uint)target.Z;
  Group? group = null;
  // The newest group of this kind, but never one that would send this target ahead of an order given for it since.
  for (int i = groups.Count - 1; i >= 0; i--) {
   var g = groups[i];
   if (g.Action == action && g.Map == map && g.Value == value && g.Def == def && g.Stuff == stuff && g.Targets.Count < TargetList.MaxEntries) { group = g; break; }
   if (g.Seen.Contains(key)) break;
  }
  if (group == null) {
   group = new Group { Action = action, Map = map, Value = value, Def = def, Stuff = stuff };
   groups.Add(group);
  }
  if (group.Seen.Add(key)) group.Targets.Add(target);
 }

 /// <summary>Sends everything collected since the last call. Called once per frame from Session.Update.</summary>
 internal static void Flush() {
  if (groups.Count == 0) return;
  var pending = groups.ToArray();
  groups.Clear();
  foreach (var g in pending) {
   if (g.Targets.Count == 0) continue;
   Session.SendOrder(g.Action, 0, value: g.Value, def: g.Def, stuff: g.Stuff, mapId: g.Map, option: TargetList.Encode(g.Targets));
  }
 }

 internal static void Clear() => groups.Clear();
}
}
