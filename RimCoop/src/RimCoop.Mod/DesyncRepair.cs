using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Silent repair of small differences (docs/SDR-PLAN.md): the host copies the parts that differ to the guest
/// that reported them, the guest applies them between the same two batches the host read them at, and the
/// following digests show whether it helped. Anything else is left to the resync.
/// </summary>
public static partial class Session {
 /// <summary>Matching digests after a repair before it counts as done.</summary>
 const int RepairProof = 5;
 static readonly StepFailureBudget lockRepairBudget = new StepFailureBudget();
 /// <summary>Host: guests whose repair is not proven yet: the tick it was read at and the clean samples since.</summary>
 static readonly Dictionary<Peer, (int tick, int clean)> repairWatch = new Dictionary<Peer, (int, int)>();
 /// <summary>Guest: a repair waiting for its batch boundary.</summary>
 static RepairOrder? pendingRepair;

 static readonly AccessTools.FieldRef<ResearchManager, ResearchProjectDef?> researchCurrent = AccessTools.FieldRefAccess<ResearchManager, ResearchProjectDef?>("currentProj");
 static readonly AccessTools.FieldRef<ResearchManager, Dictionary<ResearchProjectDef, float>> researchProgress = AccessTools.FieldRefAccess<ResearchManager, Dictionary<ResearchProjectDef, float>>("progress");
 static readonly AccessTools.FieldRef<UniqueIDsManager, int> nextThingId = AccessTools.FieldRefAccess<UniqueIDsManager, int>("nextThingID");
 static readonly AccessTools.FieldRef<Zone, List<IntVec3>> zoneCells = AccessTools.FieldRefAccess<Zone, List<IntVec3>>("cells");

 static bool IsFilthDef(string name) => DefDatabase<ThingDef>.GetNamedSilentFail(name)?.category == ThingCategory.Filth;

 // ---- host ------------------------------------------------------------------------

 /// <summary>"" when the repair was sent, otherwise why the resync has to do it.</summary>
 static string TrySilentRepair(Peer peer, int tick, DesyncClass? differs) {
  if (!RimCoopSettings.Current.silentRepair) return "off";
  if (differs == null) return "no-breakdown";
  if (repairWatch.Remove(peer)) return "came-back";
  if (!differs.Repairable) return differs.Blocker;
  if (lockHost == null || lockStepFailure.Length > 0 || worldBusy || lockHostReloadPending || checkpointCaptureQueued
      || GravshipCutscene.Running || HostOnlyWindows.AnyOpen || lockWaiting.Contains(peer) || !peer.Connected) return "busy";
  try {
   var order = ReadRepair(differs);
   order.Checkpoint = lockExpectCheckpoint.TryGetValue(peer, out long revision) ? revision : checkpointRevision;
   order.Batch = lockHost.NextBatch;
   order.Tick = lockHost.Tick;
   var payload = RepairWire.Encode(order);
   if (payload.Length == 0) return "too-large";
   if (!lockRepairBudget.Take(UnityEngine.Time.realtimeSinceStartup)) return "too-often";
   // Asks the guest for its journal while it still has the state that differed. It does not stop the guest.
   if (ThingTrace.Enabled) peer.Send(Kind.LockState, LockstepWire.Lock(LockPhase.Resync, "State mismatch at tick " + tick));
   peer.Send(Kind.Repair, payload);
   repairWatch[peer] = (lockHost.Tick, 0);
   return "";
  } catch (Exception e) {
   Log.Warning("[RimCoop] Could not prepare a silent repair: " + e);
   return "error-" + e.GetType().Name;
  }
 }

 static Map RepairMap(int id) => Find.Maps.FirstOrDefault(m => m.uniqueID == id) ?? throw new InvalidOperationException("Map " + id + " is missing");

 static RepairOrder ReadRepair(DesyncClass differs) {
  var order = new RepairOrder();
  if (differs.Research) {
   var project = Find.ResearchManager.GetProject();
   order.Research = true;
   order.ResearchProject = project?.defName ?? "";
   order.ResearchProgress = project == null ? 0 : Find.ResearchManager.GetProgress(project);
  }
  if (differs.Settings.Count > 0) {
   var objects = EditState.SettingsObjects().ToDictionary(o => o.label, o => o.root, StringComparer.Ordinal);
   foreach (var key in differs.Settings) {
    if (!objects.TryGetValue(key, out var root)) throw new InvalidOperationException("Settings object " + key + " is missing");
    order.Settings.Add(new RepairSetting { Key = key, Hash = EditState.Hash(root), State = EditState.Take(root).ToList() });
   }
  }
  foreach (int id in differs.Filth) {
   var layer = new RepairFilthLayer { Map = id };
   foreach (var filth in RepairMap(id).listerThings.AllThings.OfType<Filth>()) {
    if (filth.Destroyed) continue;
    layer.Items.Add(new RepairFilth { Id = filth.thingIDNumber, Def = filth.def.defName, X = filth.Position.x, Z = filth.Position.z, Thickness = filth.thickness,
     GrowTick = filthGrowField?.GetValue(filth) is int grow ? grow : 0, DisappearAfterTicks = filthDisappearField?.GetValue(filth) is int gone ? gone : 0 });
   }
   order.Filth.Add(layer);
   order.NextThingId = nextThingId(Find.UniqueIDsManager);
  }
  foreach (int id in differs.Designations) {
   var marks = new RepairMarks { Map = id };
   foreach (var d in RepairMap(id).designationManager.AllDesignations)
    marks.Items.Add(new RepairMark { Def = d.def.defName, Color = d.colorDef?.defName ?? "", Thing = d.target.HasThing ? d.target.Thing.thingIDNumber : -1,
     X = d.target.HasThing ? 0 : d.target.Cell.x, Z = d.target.HasThing ? 0 : d.target.Cell.z });
   order.Marks.Add(marks);
  }
  foreach (var (mapId, id) in differs.Zones) {
   var map = RepairMap(mapId);
   var zone = map.zoneManager.AllZones.First(z => z.ID == id);
   order.Zones.Add(new RepairCells { Map = mapId, Id = id, Cells = zoneCells(zone).Select(c => map.cellIndices.CellToIndex(c)).ToList() });
  }
  foreach (var (mapId, id) in differs.Areas) {
   var area = RepairMap(mapId).areaManager.AllAreas.First(a => a.ID == id);
   var cells = new RepairCells { Map = mapId, Id = id };
   int count = area.Map.cellIndices.NumGridCells;
   for (int i = 0; i < count; i++) if (area[i]) cells.Cells.Add(i);
   order.Areas.Add(cells);
  }
  return order;
 }

 static void NoteCleanSample(Peer peer) {
  if (!repairWatch.TryGetValue(peer, out var watch)) return;
  if (++watch.clean < RepairProof) { repairWatch[peer] = watch; return; }
  repairWatch.Remove(peer);
  CoopLog.Write("DESYNC", "Silent repair confirmed: " + RepairProof + " matching checks after tick " + watch.tick);
  Log.Message("[RimCoop] Silent repair confirmed after tick " + watch.tick + ".");
  AppendDesyncStats("result", watch.tick, "", "confirmed", "");
 }

 static void HandleRepairReply(Peer peer, byte[] payload) {
  string reason = Wire.Decode(payload, r => Wire.Text(r));
  if (lockHost == null || !repairWatch.TryGetValue(peer, out var watch)) return;
  repairWatch.Remove(peer);
  Log.Warning("[RimCoop] A guest could not apply the silent repair: " + reason);
  AppendDesyncStats("result", watch.tick, "", "failed", reason);
  RecoverFromMismatch(watch.tick);
 }

 static void NoteDesyncStats(int tick, DesyncClass? differs, string refusal, DesyncCause? cause) =>
  AppendDesyncStats("desync", tick, differs == null ? "" : string.Join(",", differs.Parts),
   refusal.Length == 0 ? "repair" : "resync:" + refusal, cause?.ToString() ?? "");

 /// <summary>One line per event in "Desync stats.tsv": how often the games differ, in what and how it ended.</summary>
 static void AppendDesyncStats(string kind, int tick, string parts, string outcome, string detail) {
  try {
   if (string.IsNullOrEmpty(CoopLog.Folder)) return;
   string path = Path.Combine(CoopLog.Folder, "Desync stats.tsv");
   if (!File.Exists(path)) File.WriteAllText(path, "time\tversion\tevent\ttick\tparts\toutcome\tdetail\n", Encoding.UTF8);
   string version = LoadedModManager.RunningModsListForReading.FirstOrDefault(m => m.assemblies.loadedAssemblies.Contains(typeof(Session).Assembly))?.ModMetaData?.ModVersion ?? "?";
   File.AppendAllText(path, string.Join("\t", DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture), version, kind,
    tick.ToString(CultureInfo.InvariantCulture), parts, outcome, detail.Replace('\t', ' ').Replace('\n', ' ').Replace('\r', ' ')) + "\n", Encoding.UTF8);
  } catch (Exception e) { Log.Warning("[RimCoop] Could not write the desync statistics: " + e.Message); }
 }

 // ---- guest -----------------------------------------------------------------------

 static void ReceiveRepair(byte[] payload) {
  try {
   var order = RepairWire.Decode(payload);
   if (lockClient != null && order.Checkpoint == checkpointReceiver.LastRevision) pendingRepair = order;
  } catch (Exception e) { RefuseRepair("Invalid repair: " + e.Message); }
 }

 static void RefuseRepair(string reason) {
  pendingRepair = null;
  Log.Warning("[RimCoop] Silent repair failed: " + reason);
  if (client != null && client.Connected) client.Send(Kind.Repair, Wire.Payload(w => Wire.Text(w, reason.Length > 512 ? reason.Substring(0, 512) : reason)));
 }

 /// <summary>Applies the waiting repair once every batch the host had run when reading it has run here.</summary>
 static void ApplyPendingRepair(LockstepClient state) {
  var order = pendingRepair;
  if (order == null || state != lockClient || state.NextBatch < order.Batch) return;
  if (state.NextBatch != order.Batch || state.Tick != order.Tick) { RefuseRepair("Repair for tick " + order.Tick + " arrived at tick " + state.Tick); return; }
  pendingRepair = null;
  lockSimDepth++; SimEpoch++; RoomStatsUiIsolation.Recount();
  Rand.PushState(order.Tick);
  try {
   ApplyRepair(order);
   Log.Message("[RimCoop] Applied a silent repair at tick " + order.Tick + ".");
  } catch (Exception e) {
   RefuseRepair(e.GetType().Name + ": " + e.Message);
  } finally {
   Rand.PopState();
   lockSimDepth--;
   LocalEditWatcher.Record();
  }
 }

 static void Expect(bool condition, string what) { if (!condition) throw new InvalidOperationException(what + " still differs"); }

 static void ApplyRepair(RepairOrder order) {
  if (order.Research) {
   ResearchProjectDef? project = null;
   if (order.ResearchProject.Length > 0) project = DefDatabase<ResearchProjectDef>.GetNamed(order.ResearchProject);
   researchCurrent(Find.ResearchManager) = project;
   if (project != null) researchProgress(Find.ResearchManager)[project] = order.ResearchProgress;
   Expect(Find.ResearchManager.GetProject() == project, "research");
  }
  if (order.Settings.Count > 0) {
   var objects = EditState.SettingsObjects().ToDictionary(o => o.label, o => o.root, StringComparer.Ordinal);
   foreach (var setting in order.Settings) {
    if (!objects.TryGetValue(setting.Key, out var root)) throw new InvalidOperationException("Settings object " + setting.Key + " is missing");
    var mine = EditState.Take(root);
    EditState.Apply(root, setting.State.Where(p => !mine.TryGetValue(p.Key, out var value) || value != p.Value).ToList());
    Expect(EditState.Hash(root) == setting.Hash, setting.Key);
   }
  }
  foreach (var layer in order.Filth) ApplyFilthRepair(RepairMap(layer.Map), layer);
  // Only the thing counter: the repair runs only when no other one differs.
  if (order.NextThingId >= 0) nextThingId(Find.UniqueIDsManager) = order.NextThingId;
  foreach (var marks in order.Marks) ApplyMarkRepair(RepairMap(marks.Map), marks);
  foreach (var group in order.Zones.GroupBy(z => z.Map)) ApplyZoneRepair(RepairMap(group.Key), group.ToList());
  foreach (var cells in order.Areas) {
   var area = RepairMap(cells.Map).areaManager.AllAreas.First(a => a.ID == cells.Id);
   var wanted = new HashSet<int>(cells.Cells);
   int count = area.Map.cellIndices.NumGridCells;
   for (int i = 0; i < count; i++) { bool on = wanted.Contains(i); if (area[i] != on) area[area.Map.cellIndices.IndexToCell(i)] = on; }
   Expect(area.TrueCount == wanted.Count, "area " + cells.Id);
  }
 }

 static void ApplyFilthRepair(Map map, RepairFilthLayer layer) {
  var wanted = layer.Items.ToDictionary(f => f.Id);
  var mine = new Dictionary<int, Filth>();
  foreach (var filth in map.listerThings.AllThings.OfType<Filth>().ToArray()) {
   if (filth.Destroyed) continue;
   if (wanted.TryGetValue(filth.thingIDNumber, out var f) && f.Def == filth.def.defName && f.X == filth.Position.x && f.Z == filth.Position.z) mine[f.Id] = filth;
   else filth.Destroy(DestroyMode.Vanish);
  }
  foreach (var f in layer.Items) {
   if (!mine.TryGetValue(f.Id, out var filth)) {
    filth = (Filth)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed(f.Def));
    filth.thingIDNumber = f.Id;
    GenSpawn.Spawn(filth, new IntVec3(f.X, 0, f.Z), map, WipeMode.Vanish);
    Expect(filth.Spawned, "filth " + f.Def);
   }
   filth.thickness = Math.Max(1, Math.Min(5, f.Thickness));
   filthGrowField?.SetValue(filth, f.GrowTick);
   filthDisappearField?.SetValue(filth, f.DisappearAfterTicks);
   filth.DirtyMapMesh(map);
  }
  Expect(map.listerThings.AllThings.OfType<Filth>().Count(x => !x.Destroyed) == layer.Items.Count, "filth");
 }

 static void ApplyMarkRepair(Map map, RepairMarks marks) {
  static string Key(string def, int thing, int x, int z) => def + "|" + thing + "|" + x + "|" + z;
  var wanted = new Dictionary<string, RepairMark>(StringComparer.Ordinal);
  foreach (var m in marks.Items) wanted[Key(m.Def, m.Thing, m.X, m.Z)] = m;
  var manager = map.designationManager;
  foreach (var d in manager.AllDesignations.ToArray()) {
   string key = d.target.HasThing ? Key(d.def.defName, d.target.Thing.thingIDNumber, 0, 0) : Key(d.def.defName, -1, d.target.Cell.x, d.target.Cell.z);
   if (!wanted.Remove(key)) manager.RemoveDesignation(d);
  }
  if (wanted.Count > 0) {
   var things = new Dictionary<int, Thing>();
   foreach (var thing in map.listerThings.AllThings) things[thing.thingIDNumber] = thing;
   foreach (var m in wanted.Values) {
    LocalTargetInfo target = m.Thing < 0 ? new LocalTargetInfo(new IntVec3(m.X, 0, m.Z))
     : things.TryGetValue(m.Thing, out var found) ? new LocalTargetInfo(found) : throw new InvalidOperationException("Marked thing " + m.Thing + " is missing");
    manager.AddDesignation(new Designation(target, DefDatabase<DesignationDef>.GetNamed(m.Def), m.Color.Length == 0 ? null : DefDatabase<ColorDef>.GetNamed(m.Color)));
   }
  }
  Expect(manager.AllDesignations.Count() == marks.Items.Count, "designations");
 }

 static void ApplyZoneRepair(Map map, List<RepairCells> orders) {
  var zones = orders.Select(o => (zone: map.zoneManager.AllZones.First(z => z.ID == o.Id), cells: o.Cells.Select(i => map.cellIndices.IndexToCell(i)).ToList())).ToList();
  // All removals first: a cell may move from one zone to another. A zone with no cell in common would be deleted on the way.
  foreach (var (zone, cells) in zones) {
   var wanted = new HashSet<IntVec3>(cells);
   Expect(zoneCells(zone).Any(wanted.Contains), "zone " + zone.ID);
   foreach (var cell in zoneCells(zone).Where(c => !wanted.Contains(c)).ToList()) zone.RemoveCell(cell);
  }
  foreach (var (zone, cells) in zones) {
   var mine = new HashSet<IntVec3>(zoneCells(zone));
   foreach (var cell in cells) if (!mine.Contains(cell)) zone.AddCell(cell);
   // The order of a zone's cells decides where pawns haul: the host's order.
   var list = zoneCells(zone);
   Expect(list.Count == cells.Count, "zone " + zone.ID);
   list.Clear(); list.AddRange(cells);
  }
 }

#if RIMCOOP_QA
 static bool repairInjected;

 /// <summary>QA guest, "-rimcoopinject=research|filth|settings|area|pawn": changes its own game once, for real.</summary>
 static void InjectDesync(int tick) {
  if (repairInjected || tick < 600 || !GenCommandLine.TryGetCommandLineArg("rimcoopinject", out string part) || Find.CurrentMap == null) return;
  repairInjected = true;
  var map = Find.CurrentMap;
  switch (part) {
   case "research": {
    var project = Find.ResearchManager.GetProject() ?? DefDatabase<ResearchProjectDef>.AllDefsListForReading.First(p => !p.IsFinished && p.knowledgeCategory == null);
    researchCurrent(Find.ResearchManager) = project;
    researchProgress(Find.ResearchManager)[project] = Find.ResearchManager.GetProgress(project) + 50f;
    break;
   }
   case "filth": GenSpawn.Spawn(ThingMaker.MakeThing(ThingDefOf.Filth_Dirt), map.mapPawns.FreeColonistsSpawned.First().Position, map); break;
   case "settings": {
    // A new colony may have no storage yet: a food policy is there from the start.
    var storage = EditState.SettingsObjects().Select(o => o.root).OfType<StorageSettings>().FirstOrDefault();
    if (storage != null) storage.Priority = storage.Priority == StoragePriority.Important ? StoragePriority.Critical : StoragePriority.Important;
    else {
     var filter = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.First().filter;
     filter.SetAllow(ThingDefOf.MealSimple, !filter.Allows(ThingDefOf.MealSimple));
    }
    break;
   }
   case "area": { var home = map.areaManager.Home; var cell = map.Center; home[cell] = !home[cell]; break; }
   case "pawn": { var pawn = map.mapPawns.FreeColonistsSpawned.First(); pawn.Position = GenAdj.CellsAdjacent8Way(pawn).First(c => c.Walkable(map)); break; }
   default: Log.Warning("[RimCoop QA] unknown injection " + part); return;
  }
  Log.Warning("[RimCoop QA] injected a desync: " + part + " at tick " + tick);
 }
#endif
}
}
