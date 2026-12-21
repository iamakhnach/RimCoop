using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Threading;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>Desync logs (a setting, on by default; -rimcoopdesynctrace forces them on). Read fields only: game queries can fill caches or draw RNG.</summary>
internal static class ThingTrace {
 static readonly bool forced = GenCommandLine.CommandLineArgPassed("rimcoopdesynctrace");
 internal static bool Enabled => forced || (RimCoopSettings.Current?.desyncLogs ?? false);
 static readonly TickTraceBuffer buffer = new TickTraceBuffer();
 static int ownerThread;
 static int batchId;
 static long revision;
#if RIMCOOP_QA
 internal static int QaBatchId => Session.InSimulation ? batchId : 0;
#endif
 static readonly FieldInfo? seed = AccessTools.Field(typeof(Rand), "seed");
 static readonly FieldInfo? iterations = AccessTools.Field(typeof(Rand), "iterations");
 static readonly FieldInfo? followerPawn = AccessTools.Field(typeof(Pawn_PathFollower), "pawn");
 static readonly FieldInfo? trackerPawn = AccessTools.Field(typeof(Pawn_JobTracker), "pawn");
 static readonly FieldInfo? toilIndex = AccessTools.Field(typeof(JobDriver), "curToilIndex");
 static readonly FieldInfo? reservations = AccessTools.Field(typeof(ReservationManager), "reservations");
 static readonly Dictionary<Type, FieldInfo[]> componentFields = new Dictionary<Type, FieldInfo[]>();

 internal static void Reset() {
  buffer.Clear();
  ownerThread = Environment.CurrentManagedThreadId;
  batchId = 0;
  revision = 0;
 }

 internal static void BeginBatch(int id, long checkpointRevision) {
#if RIMCOOP_QA
  batchId = id;
#endif
  if (!Enabled) return;
  ownerThread = Environment.CurrentManagedThreadId;
  batchId = id;
  revision = checkpointRevision;
 }

 internal static bool TryRecord(out int tick) {
  tick = -1;
  if (!Enabled || Volatile.Read(ref ownerThread) != Environment.CurrentManagedThreadId ||
      !Session.LockstepControllingClock || Current.Game == null) return false;
  tick = Find.TickManager.TicksGame;
  return buffer.Reserve(tick);
 }

 internal static void Record(int tick, string value) =>
  buffer.Add(tick, "b" + batchId + "/c" + revision + " " + value);

 internal static void RecordError(string message) {
  try {
   if (!TryRecord(out int tick)) return;
   int end = message.IndexOf('\n');
   int length = Math.Min(320, end < 0 ? message.Length : end);
   Record(tick, "error rng=" + RandState() + " " + message.Substring(0, length));
  } catch { }
 }

 internal static void RecordThing(char op, Thing thing, Map? map, object? extra = null) {
  if (map == null || !TryRecord(out int tick)) return;
  if (thing.def.category == ThingCategory.Mote || thing.def.category == ThingCategory.Projectile && !(thing is Spark)) return;
  if (thing is Filth filth) extra = (extra == null ? "" : extra + " ") + "x" + filth.thickness;
  Record(tick, op + thing.def.defName + "#" + thing.thingIDNumber + " m" + map.uniqueID + "@" + Cell(thing.Position)
   + (extra == null ? "" : " " + extra) + (Session.InSimulation ? "" : " OUTSIDE-SIM"));
 }

 internal static string RandState() => seed?.GetValue(null) + ":" + iterations?.GetValue(null);
 internal static string Cell(IntVec3 cell) => cell.IsValid ? cell.x + "," + cell.z : "-";
 internal static string Target(LocalTargetInfo target) => (target.Thing is Thing thing ? "#" + thing.thingIDNumber + "@" : "") + Cell(target.Cell);
 static ulong Mix(ulong value, int field) => unchecked((value ^ (uint)field) * 1099511628211UL);

 static ulong PathHash(PawnPath? path) {
  ulong hash = 14695981039346656037UL;
  if (path == null) return hash;
  for (int i = 0; i < path.NodesLeftCount; ++i) {
   var node = path.NodesReversed[i];
   hash = Mix(Mix(hash, node.x), node.z);
  }
  return hash;
 }

 static ulong InventoryHash(Pawn pawn) {
  ulong hash = 14695981039346656037UL;
  var items = pawn.inventory?.innerContainer;
  if (items == null) return hash;
  for (int i = 0; i < items.Count; ++i) hash = Mix(Mix(hash, items[i].thingIDNumber), items[i].stackCount);
  return hash;
 }

 internal static string PawnState(Pawn pawn, Job? job = null) {
  job ??= pawn.CurJob;
  var path = pawn.pather;
  return FormattableString.Invariant(
   $"p{pawn.thingIDNumber}@{Cell(pawn.Position)} job={job?.def?.defName}#{job?.loadID}/{(pawn.jobs?.curDriver is JobDriver driver ? toilIndex?.GetValue(driver) : null)}")
   + (job == null ? "" : $" A={Target(job.targetA)} B={Target(job.targetB)} C={Target(job.targetC)} expiry={job.expiryInterval}")
   + (path == null ? "" : FormattableString.Invariant(
    $" next={Cell(path.nextCell)} cost={path.nextCellCostLeft:R}/{path.nextCellCostTotal:R} path={PathHash(path.curPath):X16}"))
   + FormattableString.Invariant($" inv={InventoryHash(pawn):X16}");
 }

 internal static Pawn? PawnFor(object? instance) {
  switch (instance) {
   case Pawn pawn: return pawn;
   case JobDriver driver: return driver.pawn;
   case Pawn_PathFollower follower: return followerPawn?.GetValue(follower) as Pawn;
   case Pawn_JobTracker tracker: return trackerPawn?.GetValue(tracker) as Pawn;
   default: return null;
  }
 }

 internal static void Snapshot(Map map, List<string> detail) {
  if (!Enabled) return;
  string prefix = "map" + map.uniqueID + ".state.";
  ulong hash = 14695981039346656037UL;
  if (reservations?.GetValue(map.reservationManager) is IEnumerable entries) {
   foreach (object entry in entries) {
    var type = entry.GetType();
    var claimant = AccessTools.Field(type, "claimant")?.GetValue(entry) as Pawn;
    var job = AccessTools.Field(type, "job")?.GetValue(entry) as Job;
    var target = AccessTools.Field(type, "target")?.GetValue(entry) is LocalTargetInfo cell ? cell : LocalTargetInfo.Invalid;
    hash = Mix(Mix(Mix(Mix(Mix(hash, claimant?.thingIDNumber ?? -1), job?.loadID ?? -1),
     target.Thing?.thingIDNumber ?? -1), target.Cell.x), target.Cell.z);
   }
  }
  detail.Add(prefix + "reservations=" + hash.ToString("X16", CultureInfo.InvariantCulture));
  SnapshotWorkInputs(map, prefix, detail);
  var objectGroups = new Dictionary<string, (ulong sum, ulong xor)>(StringComparer.Ordinal);
  var activeObjects = new List<(int id, ulong hash)>();
  foreach (var thing in map.listerThings.AllThings) {
   if (thing.Destroyed || thing.def.category == ThingCategory.Mote || thing.def.category == ThingCategory.Projectile) continue;
   var pos = thing.Position;
   ulong state = Mix(Mix(Mix(Mix(14695981039346656037UL, thing.thingIDNumber), pos.x), pos.z), thing.stackCount);
   if (thing.def.useHitPoints) state = Mix(state, thing.HitPoints);
   if (thing is Filth filth) state = Mix(state, filth.thickness);
   string name = thing.def.defName;
   objectGroups.TryGetValue(name, out var group);
   objectGroups[name] = (unchecked(group.sum + state), group.xor ^ state);
   if (thing is Pawn || thing.def.category == ThingCategory.Item || thing.def.category == ThingCategory.Building)
    activeObjects.Add((thing.thingIDNumber, state));
  }
  foreach (var group in objectGroups.OrderBy(g => g.Key, StringComparer.Ordinal))
   detail.Add(FormattableString.Invariant($"{prefix}objects.{group.Key}={group.Value.sum:X16}/{group.Value.xor:X16}"));
  foreach (var item in activeObjects.OrderBy(t => t.id).Take(256))
   detail.Add(FormattableString.Invariant($"{prefix}object.{item.id}={item.hash:X16}"));
  foreach (object component in new object[] { map.wildPlantSpawner, map.steadyEnvironmentEffects, map.listerHaulables }) {
   var type = component.GetType();
   if (!componentFields.TryGetValue(type, out var fields)) {
    fields = type.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
     .Where(f => f.FieldType == typeof(int) || f.FieldType == typeof(float) || f.FieldType == typeof(bool))
     .OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
    componentFields.Add(type, fields);
   }
   detail.Add(prefix + type.Name + "=" + string.Join(" ", fields.Select(f =>
    f.Name + ":" + Convert.ToString(f.GetValue(component), CultureInfo.InvariantCulture))));
  }
 }

 // What a work giver reads besides things and reservations. The digest only counts area cells, so two
 // players can differ here unnoticed and then pick different jobs (BuildRoof on one, hauling on the other).
 static void SnapshotWorkInputs(Map map, string prefix, List<string> detail) {
  int cells = map.cellIndices.NumGridCells;
  ulong roofs = 14695981039346656037UL;
  for (int i = 0; i < cells; ++i) {
   var roof = map.roofGrid.RoofAt(i);
   if (roof != null) roofs = Mix(Mix(roofs, i), roof.index);
  }
  detail.Add(prefix + "roofs=" + roofs.ToString("X16", CultureInfo.InvariantCulture));
  foreach (var area in map.areaManager.AllAreas) {
   ulong marked = 14695981039346656037UL;
   for (int i = 0; i < cells; ++i) if (area[i]) marked = Mix(marked, i);
   detail.Add(FormattableString.Invariant($"{prefix}area.{area.ID}.{area.GetType().Name}={marked:X16}"));
  }
  if (queuedRoofRooms?.GetValue(map.autoBuildRoofAreaSetter) is ICollection queued)
   detail.Add(FormattableString.Invariant($"{prefix}autoroofqueue={queued.Count}"));
  foreach (var pawn in map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber)) {
   if (pawn.workSettings == null || workGivers?.GetValue(pawn.workSettings) is not List<WorkGiver> givers) continue;
   ulong order = 14695981039346656037UL;
   foreach (var giver in givers) order = Mix(order, giver.def.index);
   detail.Add(FormattableString.Invariant(
    $"{prefix}workorder.{pawn.thingIDNumber}={order:X16} dirty={workGiversDirty?.GetValue(pawn.workSettings)}"));
  }
 }

 static readonly FieldInfo? queuedRoofRooms = AccessTools.Field(typeof(AutoBuildRoofAreaSetter), "queuedGenerateRooms");
 static readonly FieldInfo? workGivers = AccessTools.Field(typeof(Pawn_WorkSettings), "workGiversInOrderNormal");
 static readonly FieldInfo? workGiversDirty = AccessTools.Field(typeof(Pawn_WorkSettings), "workGiversDirty");

 internal static void Flush(int tick, List<string> detail) {
  buffer.Advance(tick);
  detail.Add("operation.window=" + TickTraceBuffer.Window);
  detail.AddRange(buffer.Lines(tick));
 }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.SpawnSetup))]
static class ThingTraceSpawn {
 static void Postfix(Thing __instance, Map map, bool respawningAfterLoad) {
  if (!respawningAfterLoad) ThingTrace.RecordThing('+', __instance, map);
 }
}

[HarmonyPatch(typeof(Thing), nameof(Thing.DeSpawn))]
static class ThingTraceDespawn {
 static void Prefix(Thing __instance, DestroyMode mode) {
  if (__instance.Spawned) ThingTrace.RecordThing('-', __instance, __instance.Map, mode);
 }
}

[HarmonyPatch]
static class ThingTraceOperation {
 static readonly Dictionary<MethodBase, string> owners = new Dictionary<MethodBase, string>();

 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var target in new (Type Type, string Name)[] {
   (typeof(Pawn_PathFollower), "TryEnterNextPathCell"), (typeof(Pawn_PathFollower), "SetupMoveIntoNextCell"),
   (typeof(Pawn_PathFollower), nameof(Pawn_PathFollower.StartPath)),
   (typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.StartJob)), (typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.EndCurrentJob)),
   (typeof(JobDriver), "TryActuallyStartNextToil"), (typeof(WildPlantSpawner), "SpawnPlant"),
   (typeof(Pawn_CarryTracker), "TryDropCarriedThing"), (typeof(GenDrop), "TryDropSpawn"),
   (typeof(ReservationManager), "Reserve"), (typeof(ReservationManager), "Release"),
   (typeof(DamageWorker), "ExplosionDamageThing"), (typeof(RoofCollapserImmediate), "DropRoofInCells"),
   (typeof(Filth), nameof(Filth.ThickenFilth)), (typeof(Filth), nameof(Filth.ThinFilth)),
   (typeof(FireUtility), nameof(FireUtility.TryStartFireIn)),
   (typeof(RoofGrid), nameof(RoofGrid.SetRoof)), (typeof(AutoBuildRoofAreaSetter), "TryGenerateAreaNow"),
  }) {
   foreach (var method in AccessTools.GetDeclaredMethods(target.Type))
    if (method.Name == target.Name && !method.IsAbstract && !method.ContainsGenericParameters) yield return method;
  }
 }

 static string Name(MethodBase method) => method.DeclaringType?.Name + "." + method.Name;

 [HarmonyPriority(Priority.First)]
 static void Prefix(MethodBase __originalMethod, object? __instance, object[] __args, out string? __state) {
  __state = null;
  try {
   if (!ThingTrace.TryRecord(out int tick)) return;
   if (!owners.TryGetValue(__originalMethod, out var ownerList)) {
    var info = Harmony.GetPatchInfo(__originalMethod);
    ownerList = info == null ? "-" : string.Join(",", info.Owners.OrderBy(o => o, StringComparer.Ordinal));
    owners.Add(__originalMethod, ownerList);
   }
   __state = ThingTrace.RandState();
   var pawn = ThingTrace.PawnFor(__instance);
   ThingTrace.Record(tick, "> " + Name(__originalMethod) + " rng=" + __state + " harmony=" + ownerList
    + (pawn == null ? "" : " " + ThingTrace.PawnState(pawn, __args.OfType<Job>().FirstOrDefault()))
    + DescribeArguments(__args));
  } catch { }
 }

 static string DescribeArguments(object[] args) {
  string description = "";
  foreach (object? arg in args) {
   switch (arg) {
    case IntVec3 cell: description += " @" + ThingTrace.Cell(cell); break;
    case LocalTargetInfo target: description += " target=" + ThingTrace.Target(target); break;
    case Thing thing: description += " " + thing.def.defName + "#" + thing.thingIDNumber; break;
    case Map map: description += " m" + map.uniqueID; break;
    case Room room: description += " room" + room.ID; break;
    case RoofDef roof: description += " " + roof.defName; break;
   }
   if (description.Length > 90) break;
  }
  return description;
 }

 [HarmonyPriority(Priority.Last)]
 static void Finalizer(MethodBase __originalMethod, object? __instance, string? __state, Exception? __exception) {
  try {
   if (__state == null || !ThingTrace.TryRecord(out int tick)) return;
   var pawn = ThingTrace.PawnFor(__instance);
   ThingTrace.Record(tick, "< " + Name(__originalMethod) + " rng=" + __state + "→" + ThingTrace.RandState()
    + (__exception == null ? "" : " error=" + __exception.GetType().FullName)
    + (pawn == null ? "" : " " + ThingTrace.PawnState(pawn)));
  } catch { }
 }
}
}
