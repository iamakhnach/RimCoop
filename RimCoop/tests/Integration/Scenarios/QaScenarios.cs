#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// QA desync scenarios (qa/run.sh --scenarios, flag -rimcoopqascenarios): game situations that are known to
/// be hard to keep in step (fire, blood and other filth, explosions, combat, predators, illness, mental
/// breaks, weather) and a sweep over everything the base game and each DLC adds: incidents, game conditions,
/// creatures, buildings, usable items and drugs, abilities.
///
/// Every step:
///  1. the guest asks for the setup ("scen:run:&lt;step&gt;"): a QA command that builds the situation at the same
///     tick on every peer, so it is part of the shared game;
///  2. the game runs for the step's ticks at full speed;
///  3. every peer describes the map ("scen:state:&lt;step&gt;", "[RimCoop QA SCENSTATE] ..."); the scorer requires
///     the host's line to be identical;
///  4. a cleanup command removes what the step left (enemies, fires, conditions, test buildings) and keeps
///     at least three healthy colonists for the next step.
/// A scenario (one "[RimCoop QA CHECK] s-..." line) passes when none of its steps caused a resync and every
/// setup ran. The host's "DESYNC at tick" lines name the tick, and the step logs ("[RimCoop QA SCEN]") the
/// tick range of every step, so a desync points at the step that caused it.
/// </summary>
internal static class QaScenarios {
 internal static bool Enabled => GenCommandLine.CommandLineArgPassed("rimcoopqascenarios");

 /// <summary>QA_SWEEP_MOD=packageId: the sweeps also go over the defs of that one mod (checks s-mod-incidents ... s-mod-abilities).</summary>
 internal static readonly string? SweepMod = Environment.GetEnvironmentVariable("QA_SWEEP_MOD") is { Length: > 0 } m ? m : null;
 internal static readonly string[] Packs = SweepMod == null ? new[] { "core", "royalty", "ideology", "biotech", "anomaly", "odyssey" } : new[] { "core", "royalty", "ideology", "biotech", "anomaly", "odyssey", "mod" };
 internal static readonly string[] Sweeps = { "incidents", "conditions", "creatures", "buildings", "items", "abilities" };
 static readonly string[] Handmade = {
  "s-fire", "s-explosion", "s-blood", "s-filth", "s-raid", "s-predator", "s-disease", "s-mental",
  "s-lightning", "s-crops", "s-tame-hunt", "s-mechanitor", "s-babies", "s-slaves", "s-install-race", "s-hauling", "s-roof-collapse", "s-beam-target", "s-dev-droppod",
 };

 sealed class PlanStep {
  public string Check = "", Command = "";
  public int Ticks;
 }

 static List<PlanStep>? plan;
 static List<PlanStep> Plan => plan ??= BuildPlan();

 /// <summary>-rimcoopqascenarioonly=s-fire,s-biotech-items: run just these scenarios.</summary>
 static HashSet<string>? Only() =>
  GenCommandLine.TryGetCommandLineArg("rimcoopqascenarioonly", out string only) && !string.IsNullOrEmpty(only)
   ? new HashSet<string>(only.Split(','), StringComparer.Ordinal) : null;

 static List<PlanStep> BuildPlan() {
  var only = Only();
  var steps = new List<PlanStep>();
  foreach (var name in Handmade) {
   if (only != null && !only.Contains(name)) continue;
   if (only == null && name == "s-beam-target" && !ModsConfig.BiotechActive) continue;
   int ticks = name == "s-hauling" ? 6000 : name == "s-raid" || name == "s-crops" ? 2500 : 1500;
   steps.Add(new PlanStep { Check = name, Command = name, Ticks = ticks });
  }
  foreach (string name in new[] { "s-id-deathrest", "s-camp-wander", "s-wild-spawn" })
   if (only?.Contains(name) == true)
    steps.Add(new PlanStep { Check = name, Command = name, Ticks = 600 });
  if (only?.Contains("s-step-recovery") == true) {
   steps.Add(new PlanStep { Check = "s-step-recovery", Command = "tickfault:1", Ticks = 900 });
   steps.Add(new PlanStep { Check = "s-step-recovery", Command = "tickfault:0", Ticks = 600 });
  }
  // An error that every resync meets again: the session must stop after the allowed repairs.
  if (only?.Contains("s-step-loop") == true) steps.Add(new PlanStep { Check = "s-step-loop", Command = "tickfault:100", Ticks = 900 });
  if (only?.Contains("s-dev-cheats") == true) {
   var cheats = DevTools.QaCheats().Select((entry, i) => i + "\u001f" + entry).ToList();
   DevTools.QaDumpCheats();
   Log.Message("[RimCoop QA CHEAT] " + cheats.Count + " runs");
   foreach (var entry in cheats) Log.Message("[RimCoop QA CHEAT] listed " + string.Join(" > ", entry.Split('\u001f').Skip(2)));
   int from = GenCommandLine.TryGetCommandLineArg("rimcoopqacheatfrom", out var f) ? int.Parse(f) : 0;
   var skip = GenCommandLine.TryGetCommandLineArg("rimcoopqacheatskip", out var k) ? new HashSet<string>(k.Split(',')) : new HashSet<string>();
   var wanted = cheats.Skip(from).Where((_, i) => !skip.Contains((from + i).ToString())).ToList();
   // -rimcoopqacheatonly=<file>: only the cheats named there, one game label a line.
   if (GenCommandLine.TryGetCommandLineArg("rimcoopqacheatonly", out var list)) {
    var named = new HashSet<string>(System.IO.File.ReadAllLines(list), StringComparer.Ordinal);
    wanted = wanted.Where(entry => named.Contains(entry.Split('\u001f')[2])).ToList();
    Log.Message("[RimCoop QA CHEAT] " + wanted.Count + " of the named " + named.Count);
   }
   for (int i = 0; i < wanted.Count; i += 4)
    steps.Add(new PlanStep { Check = "s-dev-cheats", Command = "cheats:" + string.Join("\u001e", wanted.Skip(i).Take(4)), Ticks = 240 });
  }
  foreach (var pack in Packs)
   foreach (var sweep in Sweeps) {
    string check = "s-" + pack + "-" + sweep;
    if (only != null && !only.Contains(check)) continue;
    int chunks = Chunks(SweepDefs(pack, sweep).Count, ChunkSize(sweep));
    if (chunks == 0) { steps.Add(new PlanStep { Check = check, Command = "", Ticks = 0 }); continue; }
    for (int i = 0; i < chunks; i++) steps.Add(new PlanStep { Check = check, Command = "sweep:" + pack + ":" + sweep + ":" + i, Ticks = SweepTicks(sweep) });
   }
  return steps;
 }

 internal static IEnumerable<string> CheckNames => Plan.Select(s => s.Check).Distinct();

 static int Chunks(int count, int size) => (count + size - 1) / size;
 static int ChunkSize(string sweep) => sweep switch { "incidents" => 5, "conditions" => 4, "creatures" => 6, "buildings" => 25, "items" => 8, _ => 8 };
 static int SweepTicks(string sweep) => sweep switch { "incidents" => 1200, "conditions" => 1500, "creatures" => 1000, "buildings" => 500, "items" => 600, _ => 600 };

 // ---- shared state: written by commands, the same on every peer ----
 static readonly Dictionary<string, string> errors = new Dictionary<string, string>(StringComparer.Ordinal);
 static readonly HashSet<string> applied = new HashSet<string>(StringComparer.Ordinal);
 static readonly List<int> spawnedBuildings = new List<int>();
 static readonly List<int> haulingWorkers = new List<int>();
 static int haulingZoneId = -1;
 static readonly List<IntVec3> blastRoof = new List<IntVec3>();
 static int beamTargetId, heaterId, installBlueprintId;
 static readonly List<int> campAnimals = new List<int>();
 static string campInitial = "";
 static string plantResult = "";

 static readonly bool CampWanderOnly =
  GenCommandLine.TryGetCommandLineArg("rimcoopqascenarioonly", out string scenario) && scenario == "s-camp-wander";

 internal static bool TracePawn(int id) => !CampWanderOnly || campAnimals.Contains(id);

 static IntVec3 installCell;
 static long installCheckpoint;
 static bool observedInstallCheckpoint;


 static Map Map => Find.Maps.Where(m => m.IsPlayerHome).OrderBy(m => m.uniqueID).FirstOrDefault() ?? Find.CurrentMap;
 static List<Pawn> Colonists => Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).ToList();
 static IntVec3 Center => Colonists.FirstOrDefault()?.Position ?? Map.Center;

 static string PackageId(string pack) => pack == "core" ? "ludeon.rimworld" : pack == "mod" ? SweepMod! : "ludeon.rimworld." + pack;
 static bool InPack(Def def, string pack) => string.Equals(def.modContentPack?.PackageId, PackageId(pack), StringComparison.OrdinalIgnoreCase);
 static bool PackActive(string pack) => pack switch {
  "royalty" => ModsConfig.RoyaltyActive, "ideology" => ModsConfig.IdeologyActive, "biotech" => ModsConfig.BiotechActive,
  "anomaly" => ModsConfig.AnomalyActive, "odyssey" => ModsConfig.OdysseyActive, _ => true,
 };

 // Incidents that need a world target, end the game, or only work as part of a quest are left out.
 static readonly HashSet<string> SkippedIncidents = new HashSet<string>(StringComparer.Ordinal) {
  "GiveQuest_EndGame_ShipEscape", "GiveQuest_EndGame_RoyalAscent", "GiveQuest_EndGame_ArchonexusVictory",
  "GiveQuest_EndGame_MechanoidVictory", "GiveQuest_EndGame_VoidMonolith",
 };

 /// <summary>The defs a sweep goes through, in the same order on every peer.</summary>
 static List<Def> SweepDefs(string pack, string sweep) {
  if (!PackActive(pack)) return new List<Def>();
  IEnumerable<Def> defs = sweep switch {
   "incidents" => DefDatabase<IncidentDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.Worker != null && !SkippedIncidents.Contains(d.defName)
    && d.TargetTagAllowed(IncidentTargetTagDefOf.Map_PlayerHome)),
   "conditions" => DefDatabase<GameConditionDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.conditionClass != null && !d.conditionClass.IsAbstract),
   "creatures" => DefDatabase<PawnKindDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.race?.race != null && !d.RaceProps.Humanlike),
   "buildings" => DefDatabase<ThingDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.category == ThingCategory.Building && d.designationCategory != null
    && !d.IsFrame && !d.IsBlueprint && d.size.x <= 6 && d.size.z <= 6 && !d.defName.StartsWith("Ship", StringComparison.Ordinal)
    // Pawn spawners (hives, mech assemblers) belong to the creature and incident sweeps.
    && !(d.comps?.Any(c => c.compClass != null && typeof(CompSpawnerPawn).IsAssignableFrom(c.compClass)) ?? false)),
   "items" => DefDatabase<ThingDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.category == ThingCategory.Item
    && (d.IsDrug || d.HasComp(typeof(CompUsable))) && !d.HasComp(typeof(CompTargetable)) && !d.IsCorpse),
   "abilities" => DefDatabase<AbilityDef>.AllDefsListForReading.Where(d => InPack(d, pack) && d.abilityClass != null),
   _ => Enumerable.Empty<Def>(),
  };
  return defs.OrderBy(d => d.defName, StringComparer.Ordinal).ToList();
 }

 // ---- commands (every peer, same tick) ----

 /// <summary>"scen:..." QA commands.</summary>
 internal static string? Command(string what) {
  if (what == "install-checkpoint") {
   var map = Map;
   var heater = EditAddress.FindThing(heaterId);
   var blueprint = EditAddress.FindThing(installBlueprintId) as Blueprint_Install;
   bool loaded = Session.QaCheckpointRevision > installCheckpoint && heater?.Map == map &&
    blueprint?.Map == map && blueprint.Position == installCell &&
    map.listerBuildings.TryGetReinstallBlueprint(heater, out var registered) && registered == blueprint;
   observedInstallCheckpoint = true;
   Log.Message($"[RimCoop QA INSTALL] checkpoint {Session.QaCheckpointRevision} tick={Find.TickManager.TicksGame} heater={heaterId} blueprint={installBlueprintId} loaded={loaded}");
   if (!loaded) errors["s-install-race"] = "the replacement blueprint did not survive the checkpoint";
   return loaded ? null : errors["s-install-race"];
  }
  if (what == "cleanup") { Cleanup(); return null; }
  if (what.StartsWith("state:", StringComparison.Ordinal)) { LogState(what.Substring(6)); return null; }
  if (!what.StartsWith("run:", StringComparison.Ordinal)) return "Unknown QA scenario command " + what;
  string step = what.Substring(4);
  if (!applied.Add(step)) return null;
  try {
   string? error = step.StartsWith("tickfault:", StringComparison.Ordinal) ? TickFault(step.Substring(10))
    : step.StartsWith("cheats:", StringComparison.Ordinal) ? Cheats(step.Substring(7))
    : step.StartsWith("sweep:", StringComparison.Ordinal) ? Sweep(step.Substring(6)) : Handmade1(step);
   if (error != null) errors[step] = error;
   Log.Message("[RimCoop QA SCEN] setup " + step + " at tick " + Find.TickManager.TicksGame + ": " + (error ?? "ok"));
   return null;
  } catch (Exception e) {
   errors[step] = (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message;
   Log.Warning("[RimCoop QA SCEN] setup " + step + " failed: " + e);
   return null;
  }
 }

 static Pawn NewPawn(PawnKindDef kind, Faction? faction, float? age = null, DevelopmentalStage stage = DevelopmentalStage.Adult) =>
  PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true,
   fixedBiologicalAge: age, fixedChronologicalAge: age, developmentalStages: stage));

 static Pawn Colonist(float? age = null, DevelopmentalStage stage = DevelopmentalStage.Adult) {
  var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer, age, stage);
  return (Pawn)GenSpawn.Spawn(p, FreeCell(Center, 1, 1, 3f, 15f), Map);
 }

 static ThingDef? Def(string name) => DefDatabase<ThingDef>.GetNamedSilentFail(name);
 static PawnKindDef? Kind(params string[] names) => names.Select(n => DefDatabase<PawnKindDef>.GetNamedSilentFail(n)).FirstOrDefault(k => k != null);

 static bool Free(IntVec3 c, Map map) =>
  c.InBounds(map) && !c.CloseToEdge(map, 12) && c.Standable(map) && !c.Fogged(map) && c.GetEdifice(map) == null && c.GetFirstItem(map) == null
  && c.GetFirstPawn(map) == null && !c.GetTerrain(map).IsWater && !c.GetThingList(map).Any(t => t is Blueprint || t is RimWorld.Frame);

 static IntVec3 FreeCell(IntVec3 near, int w, int h, float minDistance, float maxDistance) {
  var map = Map;
  foreach (var c in GenRadial.RadialCellsAround(near, Mathf.Min(maxDistance, GenRadial.MaxRadialPatternRadius - 1f), true)) {
   if (c.DistanceTo(near) < minDistance) continue;
   bool ok = true;
   for (int x = 0; x < w && ok; x++) for (int z = 0; z < h && ok; z++) ok = Free(c + new IntVec3(x, 0, z), map);
   if (ok) return c;
  }
  // A long run fills the colony's surroundings (buildings, filth, earlier scenarios), so the nearby search can
  // come up empty. Fall back to the whole map, nearest first; the order is the same on every peer.
  foreach (var c in map.AllCells.OrderBy(c => c.DistanceToSquared(near))) {
   if (c.DistanceTo(near) < minDistance) continue;
   bool ok = true;
   for (int x = 0; x < w && ok; x++) for (int z = 0; z < h && ok; z++) ok = Free(c + new IntVec3(x, 0, z), map);
   if (ok) return c;
  }
  throw new Exception("no free " + w + "x" + h + " space anywhere on the map (near " + near + ")");
 }

 /// <summary>A free w x h area with at least <paramref name="minFertile"/> fertile cells, nearest to <paramref name="near"/> first.</summary>
 static IntVec3 FertileCell(IntVec3 near, int w, int h, int minFertile) {
  var map = Map;
  foreach (var c in map.AllCells.OrderBy(c => c.DistanceToSquared(near))) {
   int fertile = 0; bool ok = true;
   for (int x = 0; x < w && ok; x++) for (int z = 0; z < h && ok; z++) {
    var cc = c + new IntVec3(x, 0, z);
    ok = Free(cc, map);
    if (ok && cc.GetTerrain(map).fertility > 0f) fertile++;
   }
   if (ok && fertile >= minFertile) return c;
  }
  throw new Exception("no free " + w + "x" + h + " area with " + minFertile + " fertile cells on the map");
 }

 static string? Handmade1(string name) {
  var map = Map;
  var near = Center;
  switch (name) {
   case "s-fire": {
    // A wooden hut with furniture inside the home area: the fire spreads, colonists put it out.
    var cell = FreeCell(near, 7, 7, 6f, 30f);
    var wood = ThingDefOf.WoodLog;
    for (int x = 0; x < 7; x++) for (int z = 0; z < 7; z++) {
     var c = cell + new IntVec3(x, 0, z);
     map.areaManager.Home[c] = true;
     if (x == 0 || z == 0 || x == 6 || z == 6) { if (x != 3) GenSpawn.Spawn(Building(ThingDefOf.Wall, wood), c, map); }
    }
    foreach (var def in new[] { "Bed", "Table1x2c", "DiningChair", "Shelf" }.Select(Def).Where(d => d != null))
     GenSpawn.Spawn(Building(def!, wood), FreeCell(cell + new IntVec3(3, 0, 3), def!.size.x, def.size.z, 0f, 3f), map);
    var cloth = ThingMaker.MakeThing(ThingDefOf.Cloth); cloth.stackCount = 40;
    GenSpawn.Spawn(cloth, cell + new IntVec3(2, 0, 2), map);
    for (int i = 0; i < 4; i++) FireUtility.TryStartFireIn(cell + new IntVec3(1 + i, 0, 1 + i % 3), map, 1f, null);
    // And a grass fire outside, which spreads on its own.
    FireUtility.TryStartFireIn(FreeCell(near, 1, 1, 18f, 35f), map, 1f, null);
    return null;
   }
   case "s-explosion": {
    var cell = FreeCell(near, 5, 5, 8f, 30f);
    for (int x = 0; x < 5; x++) GenSpawn.Spawn(Building(ThingDefOf.Wall, ThingDefOf.WoodLog), cell + new IntVec3(x, 0, 4), map);
    var steel = ThingMaker.MakeThing(ThingDefOf.Steel); steel.stackCount = 50; GenSpawn.Spawn(steel, cell + new IntVec3(2, 0, 1), map);
    var animal = NewPawn(Kind("Muffalo", "Cow")!, null);
    GenSpawn.Spawn(animal, cell + new IntVec3(1, 0, 2), map);
    GenExplosion.DoExplosion(cell + new IntVec3(2, 0, 2), map, 3.9f, DamageDefOf.Bomb, null);
    GenExplosion.DoExplosion(FreeCell(near, 1, 1, 10f, 30f), map, 2.9f, DamageDefOf.Flame, null, chanceToStartFire: 0.6f);
    var shell = Def("Shell_HighExplosive");
    if (shell != null) { var s = ThingMaker.MakeThing(shell); s.stackCount = 3; GenSpawn.Spawn(s, FreeCell(near, 1, 1, 10f, 30f), map); }
    // An explosive in fire: it cooks off on its own.
    if (shell != null) { var c = FreeCell(near, 1, 1, 12f, 30f); var s2 = ThingMaker.MakeThing(shell); GenSpawn.Spawn(s2, c, map); FireUtility.TryStartFireIn(c, map, 1f, null); }
    // The development tools also dispatch nonstandard damage types through the shared command handler.
    var frostCell = FreeCell(near, 1, 1, 12f, 30f);
    var frostbite = DefDatabase<DamageDef>.GetNamed("Frostbite");
    string? failure = HostOrders.Apply(new Intent {
     Action = ActionKind.Dialog, Value = (int)DialogSync.Op.Mod, Def = "dev.effect",
     Map = map.uniqueID.ToString(), Option = "explosion|Frostbite|" + frostCell.x + "|" + frostCell.z + "|2",
    });
    if (failure != null) return "developer explosion refused: " + failure;
    var frost = frostCell.GetThingList(map).OfType<Explosion>().FirstOrDefault(e => e.damType == frostbite);
    if (frost?.damAmount != (frostbite.defaultDamage < 0 ? 1 : frostbite.defaultDamage))
     return "developer explosion did not use the expected Frostbite damage";
    return null;
   }
   case "s-beam-target": {
    if (Def("Gun_BeamGraser") is not ThingDef graser) return "the fixture needs Biotech's Beam Graser";
    var source = FreeCell(near, 17, 7, 4f, 38f);
    var shooter = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(shooter, source + new IntVec3(0, 0, 3), map);
    BeamTrace.Shooter = shooter.thingIDNumber;
    shooter.drafter.Drafted = true;
    shooter.equipment.DestroyAllEquipment();
    var weapon = (ThingWithComps)ThingMaker.MakeThing(graser);
    shooter.equipment.AddEquipment(weapon);

    var target = NewPawn(Kind("Muffalo")!, null);
    var start = source + new IntVec3(7, 0, 0);
    GenSpawn.Spawn(target, start, map);
    var move = JobMaker.MakeJob(JobDefOf.Goto, start + new IntVec3(8, 0, 6));
    target.jobs.StartJob(move, JobCondition.InterruptForced);

    beamTargetId = target.thingIDNumber;
    BeamTrace.InitialTarget = start;
    BeamTrace.Hits = 0;
    BeamTrace.MovedTarget = false;
    var verb = shooter.equipment.PrimaryEq?.PrimaryVerb;
    return verb is Verb_ShootBeam && verb.TryStartCastOn(target) ? null : "the Beam Graser refused the cast";
   }
   case "s-roof-collapse": {
    blastRoof.Clear();
    Func<IntVec3, bool> isolated = c => GenRadial.RadialCellsAround(c, 9f, true).All(x => Free(x, map) && !x.Roofed(map));
    var center = GenRadial.RadialCellsAround(near, 38f, true).Where(isolated).DefaultIfEmpty(IntVec3.Invalid).First();
    // Nothing near the colony after a long run: take the nearest suitable spot anywhere on the map.
    if (!center.IsValid) center = map.AllCells.OrderBy(c => c.DistanceToSquared(near)).Where(isolated).DefaultIfEmpty(IntVec3.Invalid).First();
    if (!center.IsValid) return "no isolated unroofed area for the explosion";

    var wall = GenSpawn.Spawn(Building(ThingDefOf.Wall, ThingDefOf.WoodLog), center, map);
    spawnedBuildings.Add(wall.thingIDNumber);
    for (int x = -1; x <= 1; x++)
     for (int z = -1; z <= 1; z++) {
      var cell = center + new IntVec3(x, 0, z);
      map.roofGrid.SetRoof(cell, RoofDefOf.RoofRockThin);
      blastRoof.Add(cell);
     }
    BlastTrace.Map = map;
    BlastTrace.Center = center;
    BlastTrace.Rubble = "";
    GenExplosion.DoExplosion(center, map, 1.9f, DamageDefOf.Bomb, null, damAmount: 500);
    Log.Message($"[RimCoop QA ROOF] tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} blast={ThingTrace.Cell(center)} wall={wall.thingIDNumber}");
    return null;
   }
   case "s-camp-wander": {
    if (!ModsConfig.OdysseyActive) return "the fixture needs Odyssey";
    var neighbors = new List<PlanetTile>();
    Find.WorldGrid.GetTileNeighbors(map.Tile, neighbors);
    var tile = neighbors.Where(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t) &&
      SettleInEmptyTileUtility.CanCreateMapAt(t)).OrderBy(t => t.tileId).DefaultIfEmpty(PlanetTile.Invalid).First();
    if (!tile.Valid) return "no tile for the camp";
    var passenger = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    var caravan = CaravanMaker.MakeCaravan(new List<Pawn> { passenger }, Faction.OfPlayer, tile, true);
    var error = TravelOrders.ApplyCamp(new Intent {
     Target = caravan.ID, Option = WorldTargets.Encode(new GlobalTargetInfo(tile)),
    });
    if (error != null) return error;
    var camp = Find.Maps.FirstOrDefault(m => m.Tile == tile && m.Parent.def == WorldObjectDefOf.Camp);
    if (camp == null) return "the camp map was not created";
    campAnimals.Clear();
    var animals = camp.mapPawns.AllPawnsSpawned.Where(p => p.RaceProps.Animal).OrderBy(p => p.thingIDNumber).Take(2).ToList();
    campAnimals.AddRange(animals.Select(p => p.thingIDNumber));
    if (animals.Count != 2) return "the camp did not generate two animals";
    campInitial = string.Join(";", animals.Select(p => ThingTrace.PawnState(p)));
    Log.Message($"[RimCoop QA CAMP] tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} map={camp.uniqueID} initial={campInitial}");
    return null;
   }
   case "s-wild-spawn": {
    var cell = GenRadial.RadialCellsAround(near, 35f, true)
     .Where(c => Free(c, map) && !c.Roofed(map) && PlantUtility.SnowAllowsPlanting(c, map))
     .DefaultIfEmpty(IntVec3.Invalid).First();
    if (!cell.IsValid) return "no unroofed cell for the wild plant check";
    map.terrainGrid.SetTerrain(cell, TerrainDefOf.Soil);
    foreach (var c in GenRadial.RadialCellsAround(cell, 4f, true))
     c.GetPlant(map)?.Destroy();
    PlantTrace.FixtureCheck = true;
    try {
     bool spawned = map.wildPlantSpawner.CheckSpawnWildPlantAt(cell, 1f, map.Area, false);
     var plant = cell.GetPlant(map);
     if (!spawned || plant == null) return "the native wild plant check did not spawn a plant";
     plantResult = Describe(plant);
     return null;
    } finally { PlantTrace.FixtureCheck = false; }
   }
   case "s-id-deathrest": {
    if (Def("DeathrestCapacitySerum") is not ThingDef serum) return "the fixture needs Biotech's Deathrest Capacity Serum";
    ThingIdTrace.TraceFixture();
    int before = ThingIdTrace.NextId;
    string result = SweepOne("items", serum);
    Log.Message($"[RimCoop QA ID FIXTURE {(Session.Hosting ? "HOST" : "CLIENT")}] tick={Find.TickManager.TicksGame} " +
     $"checkpoint={Session.QaCheckpointRevision} nextThingId={before}→{ThingIdTrace.NextId} item={serum.defName} result={result}");
    return ThingIdTrace.NextId > before ? null : "no Thing ID allocated for the colonist and serum";
   }
   case "s-install-race": {
    var heater = Building(Def("Heater")!, null);
    var source = FreeCell(near, 1, 1, 5f, 20f);
    var first = FreeCell(source, 1, 1, 3f, 12f);
    var second = FreeCell(first, 1, 1, 3f, 12f);
    GenSpawn.Spawn(heater, source, map);
    spawnedBuildings.Add(heater.thingIDNumber);

    string? Install(IntVec3 cell) => HostOrders.Apply(new Intent {
     Action = ActionKind.Designator,
     Def = InstallInput.Prefix + heater.thingIDNumber,
     Map = map.uniqueID.ToString(),
     Option = TargetList.Encode(new List<BatchTarget> { new BatchTarget { X = cell.x, Z = cell.z } }),
    });

    if (Install(first) is string failure) return "first install was refused: " + failure;
    if (!map.listerBuildings.TryGetReinstallBlueprint(heater, out var original)) return "first blueprint was not registered";
    spawnedBuildings.Add(original.thingIDNumber);
    if (Install(second) == null) return "second install was accepted while the first blueprint was active";
    if (!map.listerBuildings.TryGetReinstallBlueprint(heater, out var current) || current != original || !original.Spawned
      || second.GetThingList(map).OfType<Blueprint_Install>().Any()) return "duplicate order altered the map";
    original.Destroy(DestroyMode.Cancel);
    if (Install(second) is string retryFailure) return "install after cancellation was refused: " + retryFailure;
    if (!map.listerBuildings.TryGetReinstallBlueprint(heater, out var replacement) || replacement.Position != second)
     return "replacement blueprint was not registered at its target";
    spawnedBuildings.Add(replacement.thingIDNumber);
    heaterId = heater.thingIDNumber;
    installBlueprintId = replacement.thingIDNumber;
    installCell = second;
    installCheckpoint = Session.QaCheckpointRevision;
    observedInstallCheckpoint = false;
    Log.Message($"[RimCoop QA INSTALL] checkpoint {installCheckpoint} tick={Find.TickManager.TicksGame} heater={heaterId} original={original.thingIDNumber} replacement={installBlueprintId} duplicate=rejected cancel=ok retry=ok");
    return null;
   }
   case "s-hauling": {
    var resources = new[] { ThingDefOf.Steel, ThingDefOf.WoodLog, Def("BlocksGranite")! };
    var stock = FreeCell(near, 4, 3, 5f, 20f);
    var zone = new Zone_Stockpile(StorageSettingsPreset.DefaultStockpile, map.zoneManager);
    map.zoneManager.RegisterZone(zone);
    haulingZoneId = zone.ID;
    zone.settings.Priority = StoragePriority.Critical;
    zone.settings.filter.SetDisallowAll();
    foreach (var def in resources) zone.settings.filter.SetAllow(def, true);
    for (int x = 0; x < 4; x++) for (int z = 0; z < 3; z++) zone.AddCell(stock + new IntVec3(x, 0, z));
    Thing? firstStack = null;
    for (int i = 0; i < 24; i++) {
     var stack = ThingMaker.MakeThing(resources[i % resources.Length]);
     stack.stackCount = 5;
     GenSpawn.Spawn(stack, FreeCell(stock, 1, 1, 5f, 14f), map);
     if (HaulingTrace.Enabled) HaulingTrace.Stacks.Add(stack.thingIDNumber);
     firstStack ??= stack;
    }

    // Let competing WorkGivers reserve the same supply and select their own routes and delivery cells.
    for (int i = 0; i < 12 && haulingWorkers.Count < 2; i++) {
     var pawn = Colonist();
     if (pawn.WorkTypeIsDisabled(WorkTypeDefOf.Hauling)) { pawn.Destroy(); continue; }
     haulingWorkers.Add(pawn.thingIDNumber);
     foreach (var work in WorkTypeDefsUtility.WorkTypeDefsInPriorityOrder)
      if (!pawn.WorkTypeIsDisabled(work)) pawn.workSettings.SetPriority(work, work == WorkTypeDefOf.Hauling ? 3 : 0);
    }
    if (haulingWorkers.Count != 2) return "could not create two capable haulers";
    if (HaulingTrace.Enabled) {
     if (firstStack == null ||
         DefDatabase<WorkGiverDef>.GetNamedSilentFail("HaulToInventory")?.Worker is not WorkGiver_Scanner pickup ||
         EditAddress.FindThing(haulingWorkers[0]) is not Pawn firstWorker)
      return "the fixture needs Pick Up And Haul and a prepared stack";
     var job = pickup.JobOnThing(firstWorker, firstStack);
     HaulingTrace.Write("job", firstStack, $"pawn={firstWorker.thingIDNumber} picked={job?.def.defName ?? "-"}");
     if (job?.def.defName != "HaulToInventory" || !firstWorker.jobs.TryTakeOrderedJob(job, JobTag.Misc))
      return "Pick Up And Haul did not start its inventory hauling job";
    }
    return null;
   }
   case "s-blood": {
    // Bleeding colonists drip blood while they walk to bed; doctors tend them.
    var pawns = Colonists.Take(2).ToList();
    pawns.Add(Colonist());
    foreach (var p in pawns)
     for (int i = 0; i < 3; i++) p.TakeDamage(new DamageInfo(i == 0 ? DamageDefOf.Cut : i == 1 ? DamageDefOf.Stab : DamageDefOf.Scratch, 7f));
    var bed = Def("HospitalBed") ?? ThingDefOf.Bed;
    GenSpawn.Spawn(Building(bed, ThingDefOf.WoodLog), FreeCell(near, bed.size.x, bed.size.z, 4f, 20f), map);
    var medicine = ThingMaker.MakeThing(ThingDefOf.MedicineIndustrial); medicine.stackCount = 10;
    GenSpawn.Spawn(medicine, FreeCell(near, 1, 1, 2f, 15f), map);
    var animal = NewPawn(Kind("Muffalo", "Cow")!, null);
    GenSpawn.Spawn(animal, FreeCell(near, 1, 1, 6f, 25f), map);
    animal.TakeDamage(new DamageInfo(DamageDefOf.Cut, 10f));
    return null;
   }
   case "s-filth": {
    var filth = new[] { "Filth_Dirt", "Filth_Blood", "Filth_Vomit", "Filth_Ash", "Filth_AnimalFilth", "Filth_RubbleRock", "Filth_Fuel", "Filth_Slime" }
     .Select(Def).Where(d => d != null).ToList();
    var cell = FreeCell(near, 6, 6, 4f, 25f);
    for (int x = 0; x < 6; x++) for (int z = 0; z < 6; z++) {
     var c = cell + new IntVec3(x, 0, z);
     map.areaManager.Home[c] = true;
     FilthMaker.TryMakeFilth(c, map, filth[(x + z) % filth.Count], 2);
    }
    // Floors to clean and to track dirt over, and a pawn sick enough to vomit.
    var floor = DefDatabase<TerrainDef>.GetNamedSilentFail("WoodPlankFloor");
    if (floor != null) for (int x = 0; x < 6; x++) map.terrainGrid.SetTerrain(cell + new IntVec3(x, 0, 6), floor);
    var poisoned = Colonists.First();
    poisoned.health.AddHediff(HediffMaker.MakeHediff(HediffDefOf.FoodPoisoning, poisoned));
    return null;
   }
   case "s-dev-droppod": {
    // The game's cheat "Drop pod raid at location": it ends by arming the game's own targeting cursor. The
    // shared command carries the sender's cell, so the raid must land there at once on every player.
    var faction = Find.FactionManager.AllFactionsListForReading.Where(f => f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && !f.temporary && !f.Hidden)
     .OrderBy(f => f.loadID).FirstOrDefault() ?? throw new Exception("no hostile humanlike faction");
    var cell = FreeCell(near, 3, 3, 12f, 30f);
    string choices = string.Join("\u001e", new[] { faction.Name + " (" + faction.def.defName + ")", "100 points", "1 tile radius" }
     .Select(label => "-1\u001d" + label));
    string? failure = HostOrders.Apply(new Intent {
     Action = ActionKind.Dialog, Value = (int)DialogSync.Op.Mod, Def = "dev.game", Map = map.uniqueID.ToString(),
     Option = DevTools.OnePoint + "|" + cell.x + "|" + cell.z + "|" + cell.x + "|" + cell.z + "|Drop pod raid at location...|" + choices,
    });
    bool aiming = Find.Targeter.IsTargeting;
    if (aiming) Find.Targeter.StopTargeting();
    int pods = map.listerThings.AllThings.Count(t => t.def.defName == "DropPodIncoming" && t.Position.InHorDistOf(cell, 6f));
    Log.Message("[RimCoop QA SCEN] s-dev-droppod cell " + cell + " pods " + pods + " targeting " + aiming + " result " + (failure ?? "ok"));
    if (failure != null) return "developer raid refused: " + failure;
    if (aiming) return "the raid left a local targeting cursor on this player";
    return pods > 0 ? null : "no drop pod appeared at the chosen cell";
   }
   case "s-raid": {
    var faction = Find.FactionManager.AllFactionsListForReading.Where(f => f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && !f.temporary && !f.Hidden)
     .OrderBy(f => f.loadID).FirstOrDefault() ?? throw new Exception("no hostile humanlike faction");
    // Two drafted riflemen so that there is real shooting (projectiles, misses, wounds, blood).
    var rifle = Def("Gun_AssaultRifle") ?? Def("Gun_BoltActionRifle");
    for (int i = 0; i < 2; i++) {
     var p = Colonist();
     if (rifle != null) { p.equipment.DestroyAllEquipment(); p.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(rifle)); }
     p.drafter.Drafted = true;
    }
    var parms = new IncidentParms { target = map, faction = faction, points = 350f, forced = true,
     raidStrategy = RaidStrategyDefOf.ImmediateAttack, raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn };
    return IncidentDefOf.RaidEnemy.Worker.TryExecute(parms) ? null : "the raid did not start";
   }
   case "s-predator": {
    var predator = NewPawn(Kind("Warg", "Cougar", "Wolf_Timber")!, null);
    GenSpawn.Spawn(predator, FreeCell(near, 1, 1, 15f, 35f), map);
    if (predator.needs?.food != null) predator.needs.food.CurLevel = 0f;
    for (int i = 0; i < 3; i++) GenSpawn.Spawn(NewPawn(Kind("Hare", "Deer", "Squirrel")!, null), FreeCell(near, 1, 1, 15f, 35f), map);
    var manhunter = NewPawn(Kind("Boar", "Wildboar", "Muffalo")!, null);
    GenSpawn.Spawn(manhunter, FreeCell(near, 1, 1, 14f, 35f), map);
    manhunter.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Manhunter, forced: true);
    return null;
   }
   case "s-disease": {
    var names = new[] { "Flu", "Plague", "Malaria", "GutWorms", "WoundInfection", "SleepingSickness", "MuscleParasites", "FibrousMechanites" };
    var pawns = Colonists;
    int n = 0;
    foreach (var def in names.Select(DefDatabase<HediffDef>.GetNamedSilentFail).Where(d => d != null)) {
     var p = pawns[n++ % pawns.Count];
     if (def == HediffDefOf.WoundInfection) p.TakeDamage(new DamageInfo(DamageDefOf.Cut, 5f));
     p.health.AddHediff(HediffMaker.MakeHediff(def, p, def == HediffDefOf.WoundInfection ? p.health.hediffSet.GetNotMissingParts().FirstOrDefault(x => x.depth == BodyPartDepth.Outside) : null));
    }
    var bed = Def("HospitalBed") ?? ThingDefOf.Bed;
    GenSpawn.Spawn(Building(bed, ThingDefOf.WoodLog), FreeCell(near, bed.size.x, bed.size.z, 4f, 20f), map);
    var medicine = ThingMaker.MakeThing(ThingDefOf.MedicineHerbal); medicine.stackCount = 20;
    GenSpawn.Spawn(medicine, FreeCell(near, 1, 1, 2f, 15f), map);
    return null;
   }
   case "s-mental": {
    var a = Colonist(); var b = Colonist(); var c = Colonist(); var d = Colonist();
    a.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Berserk, forced: true);
    b.interactions.StartSocialFight(c);
    var spree = DefDatabase<MentalStateDef>.GetNamedSilentFail("FireStartingSpree");
    if (spree != null) d.mindState.mentalStateHandler.TryStartMentalState(spree, forced: true);
    var tantrum = DefDatabase<MentalStateDef>.GetNamedSilentFail("Tantrum");
    var e = Colonist();
    if (tantrum != null) e.mindState.mentalStateHandler.TryStartMentalState(tantrum, forced: true);
    return null;
   }
   case "s-lightning": {
    map.weatherManager.TransitionTo(DefDatabase<WeatherDef>.GetNamedSilentFail("RainyThunderstorm") ?? WeatherDefOf.Clear);
    for (int i = 0; i < 4; i++) map.weatherManager.eventHandler.AddEvent(new WeatherEvent_LightningStrike(map, FreeCell(near, 1, 1, 10f + 4f * i, 40f)));
    var flash = DefDatabase<GameConditionDef>.GetNamedSilentFail("Flashstorm");
    if (flash != null) map.gameConditionManager.RegisterCondition(GameConditionMaker.MakeCondition(flash, 1200));
    return null;
   }
   case "s-crops": {
    var crops = new[] { "Plant_Rice", "Plant_Potato", "Plant_Corn", "Plant_Haygrass" }.Select(Def).Where(d => d != null).Select(d => d!).ToList();
    if (crops.Count == 0) throw new Exception("no crop");
    // Later in the year the first crop may be out of season; take one that grows now, else the first and
    // plant it regardless (the scenario then checks sowing and harvesting, not growth).
    var plant = crops.FirstOrDefault(d => PlantUtility.GrowthSeasonNow(Map, d)) ?? crops[0];
    var cell = FertileCell(near, 6, 5, 20);
    var zone = new Zone_Growing(map.zoneManager);
    map.zoneManager.RegisterZone(zone);
    for (int x = 0; x < 6; x++) for (int z = 0; z < 5; z++) {
     var c = cell + new IntVec3(x, 0, z);
     if (c.GetTerrain(map).fertility <= 0f) continue;
     zone.AddCell(c);
     if (z < 3) { var p = (Plant)ThingMaker.MakeThing(plant); p.Growth = z == 0 ? 1f : 0.5f; GenSpawn.Spawn(p, c, map); }
    }
    if (zone.Cells.Count == 0) { zone.Delete(); return "no fertile cells for the growing zone anywhere on the map"; }
    zone.SetPlantDefToGrow(plant);
    // Trees to cut and wild berries to harvest.
    foreach (var tree in new[] { "Plant_TreeOak", "Plant_TreePoplar", "Plant_Berry" }.Select(Def).Where(d => d != null)) {
     var t = (Plant)ThingMaker.MakeThing(tree!); t.Growth = 1f;
     var c = FreeCell(near, 1, 1, 6f, 30f);
     GenSpawn.Spawn(t, c, map);
     map.designationManager.AddDesignation(new Designation(t, tree!.plant.IsTree ? DesignationDefOf.CutPlant : DesignationDefOf.HarvestPlant));
    }
    return null;
   }
   case "s-tame-hunt": {
    var tame = NewPawn(Kind("Muffalo", "Cow", "Alpaca")!, null);
    GenSpawn.Spawn(tame, FreeCell(near, 1, 1, 6f, 25f), map);
    map.designationManager.AddDesignation(new Designation(tame, DesignationDefOf.Tame));
    var food = ThingMaker.MakeThing(Def("Hay") ?? ThingDefOf.RawPotatoes); food.stackCount = 50;
    GenSpawn.Spawn(food, FreeCell(near, 1, 1, 2f, 15f), map);
    var prey = NewPawn(Kind("Deer", "Hare", "Ibex")!, null);
    GenSpawn.Spawn(prey, FreeCell(near, 1, 1, 10f, 30f), map);
    map.designationManager.AddDesignation(new Designation(prey, DesignationDefOf.Hunt));
    var hunter = Colonist();
    var gun = Def("Gun_BoltActionRifle");
    if (gun != null) { hunter.equipment.DestroyAllEquipment(); hunter.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(gun)); }
    // A tame animal to train and to slaughter.
    var pet = NewPawn(Kind("Husky", "LabradorRetriever", "Muffalo")!, Faction.OfPlayer);
    GenSpawn.Spawn(pet, FreeCell(near, 1, 1, 3f, 20f), map);
    pet.training.SetWantedRecursive(TrainableDefOf.Obedience, true);
    var meat = NewPawn(Kind("Chicken", "Muffalo")!, Faction.OfPlayer);
    GenSpawn.Spawn(meat, FreeCell(near, 1, 1, 3f, 20f), map);
    map.designationManager.AddDesignation(new Designation(meat, DesignationDefOf.Slaughter));
    return null;
   }
   case "s-mechanitor": {
    if (!ModsConfig.BiotechActive) return null;
    var p = Colonist();
    var link = DefDatabase<HediffDef>.GetNamedSilentFail("MechlinkImplant") ?? throw new Exception("no mechlink");
    p.health.AddHediff(link, p.health.hediffSet.GetBrain());
    foreach (var kind in new[] { "Mech_Lifter", "Mech_Militor", "Mech_Constructoid", "Mech_Cleansweeper", "Mech_Agrihand" }.Select(n => DefDatabase<PawnKindDef>.GetNamedSilentFail(n)).Where(k => k != null)) {
     var mech = NewPawn(kind!, Faction.OfPlayer);
     GenSpawn.Spawn(mech, FreeCell(near, 1, 1, 2f, 15f), map);
     p.relations.AddDirectRelation(PawnRelationDefOf.Overseer, mech);
    }
    // Work for them: a wall to build, filth to clean, rock chunks to haul.
    GenConstruct.PlaceBlueprintForBuild(ThingDefOf.Wall, FreeCell(near, 1, 1, 4f, 20f), map, Rot4.North, Faction.OfPlayer, ThingDefOf.WoodLog);
    var wood = ThingMaker.MakeThing(ThingDefOf.WoodLog); wood.stackCount = 30; GenSpawn.Spawn(wood, FreeCell(near, 1, 1, 3f, 15f), map);
    for (int i = 0; i < 5; i++) { var c = FreeCell(near, 1, 1, 3f, 15f); map.areaManager.Home[c] = true; FilthMaker.TryMakeFilth(c, map, Def("Filth_Dirt")!, 2); }
    var gestator = Def("MechGestator");
    if (gestator != null) GenSpawn.Spawn(Building(gestator, null), FreeCell(near, gestator.size.x, gestator.size.z, 5f, 25f), map);
    return null;
   }
   case "s-babies": {
    if (!ModsConfig.BiotechActive) return null;
    var baby = Colonist(0.4f, DevelopmentalStage.Baby);
    if (baby.needs?.food != null) baby.needs.food.CurLevel = 0.05f;
    var child = Colonist(6f, DevelopmentalStage.Child);
    var crib = Def("Crib");
    if (crib != null) GenSpawn.Spawn(Building(crib, ThingDefOf.WoodLog), FreeCell(near, crib.size.x, crib.size.z, 3f, 20f), map);
    var food = ThingMaker.MakeThing(Def("BabyFood") ?? ThingDefOf.MealSimple); food.stackCount = 10;
    GenSpawn.Spawn(food, FreeCell(near, 1, 1, 2f, 15f), map);
    var school = Def("SchoolDesk");
    if (school != null) GenSpawn.Spawn(Building(school, ThingDefOf.WoodLog), FreeCell(near, school.size.x, school.size.z, 3f, 20f), map);
    // A pregnancy close to term.
    var mother = Colonists.FirstOrDefault(x => x.gender == Gender.Female && x.ageTracker.AgeBiologicalYears >= 18);
    var pregnant = DefDatabase<HediffDef>.GetNamedSilentFail("PregnantHuman");
    if (mother != null && pregnant != null && !mother.health.hediffSet.HasHediff(pregnant)) {
     var father = Colonists.FirstOrDefault(x => x.gender == Gender.Male);
     var h = (HediffWithParents)HediffMaker.MakeHediff(pregnant, mother);
     h.SetParents(mother, father, null);
     mother.health.AddHediff(h);
     h.Severity = 0.995f;
    }
    _ = child;
    return null;
   }
   case "s-slaves": {
    if (!ModsConfig.IdeologyActive) return null;
    var faction = Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && f.def.humanlikeFaction && f.def.basicMemberKind != null && !f.Hidden).OrderBy(f => f.loadID).FirstOrDefault();
    var slaves = new List<Pawn>();
    for (int i = 0; i < 3; i++) {
     var s = NewPawn(faction?.def.basicMemberKind ?? PawnKindDefOf.Colonist, faction);
     GenSpawn.Spawn(s, FreeCell(near, 1, 1, 3f, 20f), map);
     s.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Slave);
     slaves.Add(s);
    }
    if (!SlaveRebellionUtility.StartSlaveRebellion(slaves[0], true)) Log.Message("[RimCoop QA SCEN] the slave rebellion did not start");
    return null;
   }
   default: return "unknown scenario " + name;
  }
 }

 static Thing Building(ThingDef def, ThingDef? stuff) {
  var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(def) : null);
  if (def.CanHaveFaction) thing.SetFaction(Faction.OfPlayer);
  return thing;
 }

 static string? TickFault(string count) {
  Session.QaTickFaults = int.Parse(count);
  return null;
 }

 static string? Cheats(string entries) {
  foreach (var entry in entries.Split('\u001e')) {
   if (Map == null) { Log.Message("[RimCoop QA CHEAT] no map left, not run: " + entry.Split('\u001f')[0]); return null; }
   var colonist = Colonists.FirstOrDefault();
   if (colonist == null) colonist = Colonist();
   // A cheat that throws must not take the rest of its group with it.
   try { DevTools.QaCheat(entry, Map, colonist, FreeCell(colonist.Position, 3, 3, 8f, 30f)); }
   catch (Exception e) { Log.Message("[RimCoop QA CHEAT] " + entry.Split('\u001f')[0] + " threw " + e.GetType().Name + " at " + e.StackTrace?.Split('\n').FirstOrDefault(l => l.Contains(" at "))?.Trim()); }
  }
  return null;
 }

 static string? Sweep(string arg) {
  var p = arg.Split(':');
  if (p.Length != 3 || !int.TryParse(p[2], out int chunk)) return "bad sweep " + arg;
  string pack = p[0], sweep = p[1];
  int size = ChunkSize(sweep);
  var defs = SweepDefs(pack, sweep).Skip(chunk * size).Take(size).ToList();
  var results = new List<string>();
  foreach (var def in defs) {
   string result;
   // Written before the attempt, so a crash inside it still names the def.
   Log.Message("[RimCoop QA SCEN] " + arg + " trying " + def.defName);
   try { result = SweepOne(sweep, def); }
   catch (Exception e) { result = "error " + (e.InnerException ?? e).GetType().Name + ": " + (e.InnerException ?? e).Message; }
   results.Add(def.defName + "=" + result);
  }
  Log.Message("[RimCoop QA SCEN] " + arg + ": " + string.Join(", ", results));
  return null;
 }

 static string SweepOne(string sweep, Def def) {
  var map = Map;
  var near = Center;
  switch (sweep) {
   case "incidents": {
    var inc = (IncidentDef)def;
    var parms = StorytellerUtility.DefaultParmsNow(inc.category, map);
    parms.forced = true;
    if (parms.points > 500f) parms.points = 500f;
    if (!inc.Worker.CanFireNow(parms)) return "cannot fire";
    return inc.Worker.TryExecute(parms) ? "fired" : "did not fire";
   }
   case "conditions": {
    var cond = GameConditionMaker.MakeCondition((GameConditionDef)def, 1500);
    if (cond is GameCondition_PsychicEmanation emanation) emanation.gender = Gender.Male;
    map.gameConditionManager.RegisterCondition(cond);
    return "on";
   }
   case "creatures": {
    var kind = (PawnKindDef)def;
    Faction? faction = kind.RaceProps.IsMechanoid ? Faction.OfMechanoids : kind.RaceProps.IsAnomalyEntity ? Faction.OfEntities : null;
    var pawn = NewPawn(kind, faction);
    GenSpawn.Spawn(pawn, FreeCell(near, 1, 1, 14f, 40f), map);
    if (faction == null && kind.RaceProps.Animal && pawn.thingIDNumber % 2 == 0) pawn.mindState.mentalStateHandler.TryStartMentalState(MentalStateDefOf.Manhunter, forced: true);
    if (faction != null && pawn.Faction != null && pawn.Faction.HostileTo(Faction.OfPlayer)) {
     // Hostile mechs and entities need a lord to attack the colony; without one they wander.
     Verse.AI.Group.LordMaker.MakeNewLord(pawn.Faction, new LordJob_AssaultColony(pawn.Faction, false, false, false, false, false), map, new[] { pawn });
    }
    return "spawned";
   }
   case "buildings": {
    var td = (ThingDef)def;
    var stuff = td.MadeFromStuff ? GenStuff.DefaultStuffFor(td) : null;
    // Only where a player could build it (terrain, substructure, place workers): a gravship part put on
    // bare ground broke the power net and then the map's loading for both players.
    IntVec3? spot = null;
    foreach (var c in GenRadial.RadialCellsAround(near, GenRadial.MaxRadialPatternRadius - 1f, true)) {
     if (c.DistanceTo(near) < 10f) continue;
     var rect = GenAdj.OccupiedRect(c, Rot4.North, td.size);
     if (!rect.Cells.All(x => Free(x, map))) continue;
     if (!GenConstruct.CanPlaceBlueprintAt(td, c, Rot4.North, map, false, null, null, stuff).Accepted) continue;
     spot = c;
     break;
    }
    if (spot == null) return "no legal place";
    var thing = Building(td, stuff);
    var spawned = GenSpawn.Spawn(thing, spot.Value, map, Rot4.North);
    spawnedBuildings.Add(spawned.thingIDNumber);
    return "built";
   }
   case "items": {
    var td = (ThingDef)def;
    var user = Colonist();
    var thing = ThingMaker.MakeThing(td, td.MadeFromStuff ? GenStuff.DefaultStuffFor(td) : null);
    GenSpawn.Spawn(thing, user.Position, map);
    var usable = thing.TryGetComp<CompUsable>();
    if (usable != null) {
     var can = usable.CanBeUsedBy(user, true, true);
     if (!can.Accepted) return "not usable: " + can.Reason;
     usable.UsedBy(user);
     return "used";
    }
    if (td.IsIngestible) { thing.Ingested(user, 0f); return "ingested"; }
    return "nothing to do";
   }
   case "abilities": {
    var ad = (AbilityDef)def;
    var caster = Colonist();
    if (ad.IsPsycast && ModsConfig.RoyaltyActive) {
     caster.ChangePsylinkLevel(6, false);
     caster.psychicEntropy?.OffsetPsyfocusDirectly(1f);
    }
    if (ModsConfig.BiotechActive && caster.genes != null) {
     foreach (var gene in DefDatabase<GeneDef>.AllDefsListForReading.Where(g => g.abilities != null && g.abilities.Contains(ad)).OrderBy(g => g.defName).Take(1))
      caster.genes.AddGene(gene, true);
     foreach (var resource in caster.genes.GenesListForReading.OfType<Gene_Resource>()) resource.Value = resource.Max;
    }
    if (caster.abilities.GetAbility(ad, true) == null) caster.abilities.GainAbility(ad);
    var ability = caster.abilities.GetAbility(ad, true) ?? throw new Exception("ability not granted");
    var other = Colonist();
    var animal = NewPawn(Kind("Muffalo", "Cow")!, null);
    GenSpawn.Spawn(animal, FreeCell(caster.Position, 1, 1, 3f, 12f), map);
    var cell = FreeCell(caster.Position, 1, 1, 3f, 10f);
    foreach (var target in new[] { new LocalTargetInfo(caster), new LocalTargetInfo(other), new LocalTargetInfo(animal), new LocalTargetInfo(cell) }) {
     bool valid;
     try { valid = ability.CanApplyOn(target) && (ability.verb == null || ability.verb.ValidateTarget(target, false)); } catch { valid = false; }
     if (!valid) continue;
     return ability.Activate(target, target) ? "cast on " + (target.HasThing ? target.Thing.def.defName : "cell") : "refused on " + (target.HasThing ? target.Thing.def.defName : "cell");
    }
    return "no valid target";
   }
  }
  return "unknown sweep";
 }

 /// <summary>Removes what a step left, so the next one starts from a quiet colony.</summary>
 static void Cleanup() {
  var map = Map;
  // First every pawn that stays drops what it is doing: a job aimed at a pawn or thing that the cleanup
  // removes would otherwise look up the removed target's cell (a tend job then crashed the game in PathGrid).
  foreach (var p in map.mapPawns.AllPawnsSpawned.OrderBy(x => x.thingIDNumber).ToList())
   try { p.jobs?.StopAll(); p.pather?.StopDead(); } catch (Exception e) { Log.Warning("[RimCoop QA SCEN] stopping jobs of " + p + ": " + e.Message); }
  foreach (var cond in map.gameConditionManager.ActiveConditions.ToList()) cond.End();
  foreach (var cond in Find.World.gameConditionManager.ActiveConditions.ToList()) cond.End();
  map.weatherManager.TransitionTo(WeatherDefOf.Clear);
  foreach (var p in map.mapPawns.AllPawnsSpawned.OrderBy(x => x.thingIDNumber).ToList()) {
   if (p.Destroyed) continue;
   bool ours = p.Faction == Faction.OfPlayer || p.IsPrisonerOfColony || p.IsSlaveOfColony;
   try {
    if (!ours || p.mindState?.mentalStateHandler?.CurStateDef == MentalStateDefOf.Manhunter) { p.Destroy(); continue; }
    if (p.IsSlaveOfColony || p.IsPrisonerOfColony) { p.Destroy(); continue; }
    p.mindState?.mentalStateHandler?.Reset();
    if (p.drafter != null) p.drafter.Drafted = false;
   } catch (Exception e) { Log.Warning("[RimCoop QA SCEN] cleanup of " + p + ": " + e.Message); }
  }
  foreach (var t in map.listerThings.AllThings.Where(t => t is Fire || t is Corpse || t is Filth || t is Projectile || t is Explosion).OrderBy(t => t.thingIDNumber).ToList())
   if (!t.Destroyed) try { t.Destroy(); } catch { }
  foreach (int id in spawnedBuildings) { var b = EditAddress.FindThing(id); if (b != null && !b.Destroyed) try { b.Destroy(); } catch { } }
  spawnedBuildings.Clear();
  foreach (int id in haulingWorkers) if (EditAddress.FindThing(id) is Pawn worker && !worker.Destroyed) worker.Destroy();
  haulingWorkers.Clear();
  HaulingTrace.Stacks.Clear();
  if (haulingZoneId >= 0) map.zoneManager.AllZones.FirstOrDefault(z => z.ID == haulingZoneId)?.Delete();
  haulingZoneId = -1;
  foreach (var cell in blastRoof) if (cell.Roofed(map)) map.roofGrid.SetRoof(cell, null);
  blastRoof.Clear();
  BlastTrace.Map = null;
  if (EditAddress.FindThing(BeamTrace.Shooter) is Pawn shooter && !shooter.Destroyed) shooter.Destroy();
  if (EditAddress.FindThing(beamTargetId) is Pawn target && !target.Destroyed) target.Destroy();
  BeamTrace.Shooter = 0;
  beamTargetId = 0;
  // The colonists a step made (test casters, item users) leave again; the original colonists stay.
  var colonists = Colonists;
  foreach (var p in colonists.Skip(6)) try { p.Destroy(); } catch { }
  foreach (var p in Colonists) {
   DevTools.HealPawn(p);
   if (p.needs?.food != null) p.needs.food.CurLevel = p.needs.food.MaxLevel;
   if (p.needs?.rest != null) p.needs.rest.CurLevel = p.needs.rest.MaxLevel;
  }
  for (int i = Colonists.Count; i < 3; i++) Colonist();
  foreach (var p in map.mapPawns.AllPawnsSpawned.OrderBy(x => x.thingIDNumber).ToList()) try { p.jobs?.StopAll(); } catch { }
  Log.Message("[RimCoop QA SCEN] cleanup at tick " + Find.TickManager.TicksGame + ", colonists " + Colonists.Count);
 }

 static void LogState(string step) {
  var map = Map;
  if (step == "s-camp-wander" && !errors.ContainsKey(step)) {
   var animals = campAnimals.Select(id => EditAddress.FindThing(id) as Pawn).ToList();
   string state = string.Join(";", animals.OfType<Pawn>().Select(p => ThingTrace.PawnState(p)));
   Log.Message($"[RimCoop QA CAMP] tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} final={state}");
   if (animals.Any(p => p == null || !p.Spawned) || state == campInitial)
    errors[step] = "the two camp animals did not produce observable job or movement changes";
  }
  if (step == "s-wild-spawn" && !errors.ContainsKey(step))
   Log.Message($"[RimCoop QA WILD] tick={Find.TickManager.TicksGame} plant={plantResult}");
  if (step == "s-beam-target" && !errors.ContainsKey(step)) {
   BeamTrace.Write($"hits={BeamTrace.Hits} movedTarget={BeamTrace.MovedTarget}");
   if (BeamTrace.Hits == 0 || !BeamTrace.MovedTarget) errors[step] = "no beam hit was observed against the moving target";
  }
  if (step == "s-roof-collapse" && !errors.ContainsKey(step)) {
   int roofs = blastRoof.Count(c => c.Roofed(map));
   Log.Message($"[RimCoop QA ROOF] tick={Find.TickManager.TicksGame} checkpoint={Session.QaCheckpointRevision} roofs={roofs} rubble={BlastTrace.Rubble}");
   if (roofs != 0 || BlastTrace.Rubble.Length == 0) errors[step] = "the blast did not collapse the test roof and make rubble";
  }
  if (step == "s-hauling" && !errors.ContainsKey(step)) {
   var zone = map.zoneManager.AllZones.FirstOrDefault(z => z.ID == haulingZoneId);
   var stored = zone == null ? 0 : zone.Cells.SelectMany(c => c.GetThingList(map))
    .Where(t => t.def == ThingDefOf.Steel || t.def == ThingDefOf.WoodLog || t.def.defName == "BlocksGranite")
    .Sum(t => t.stackCount);
   Log.Message("[RimCoop QA SCEN] s-hauling delivered " + stored + " of 120 prepared items");
   if (stored < 30) errors[step] = "only " + stored + " items reached the stockpile";
  }
  var sb = new StringBuilder();
  // Motes (floating text, smoke) are pictures that each player makes for what their own camera shows.
  var things = map.listerThings.AllThings.Where(t => !t.Destroyed && t.def.category != ThingCategory.Mote).OrderBy(t => t.thingIDNumber).ToList();
  foreach (var t in things) sb.Append(Describe(t)).Append(';');
  string thingHash = Hash(sb.ToString());
  sb.Clear();
  // Per kind of thing, so a difference names where to look; and every thing that is not a plant or natural
  // rock, so the scorer can name the first thing that differs.
  string groups = string.Join(",", things.GroupBy(Group).OrderBy(g => g.Key, StringComparer.Ordinal)
   .Select(g => g.Key + ":" + g.Count() + "/" + Hash(string.Join(";", g.Select(Describe)))));
  Log.Message("[RimCoop QA SCENDETAIL] " + step + " " + string.Join(";", things.Where(t => Group(t) != "Plant" && Group(t) != "Rock").Select(Describe)));
  foreach (var p in map.mapPawns.AllPawnsSpawned.OrderBy(p => p.thingIDNumber))
   sb.Append(p.thingIDNumber).Append(':').Append((int)(p.health.summaryHealth.SummaryHealthPercent * 1000f)).Append(':').Append(p.CurJobDef?.defName)
    .Append(':').Append(p.mindState?.mentalStateHandler?.CurStateDef?.defName).Append(':').Append(p.health.hediffSet.hediffs.Count).Append(';');
  string pawnHash = Hash(sb.ToString());
  int filth = things.Count(t => t is Filth), fires = things.Count(t => t is Fire), plants = things.Count(t => t is Plant);
  string text = "[RimCoop QA SCENSTATE] " + step + " things=" + things.Count + "/" + thingHash + " pawns=" + map.mapPawns.AllPawnsSpawnedCount + "/" + pawnHash
   + " groups=" + groups + " filth=" + filth + " fires=" + fires + " plants=" + plants + " weather=" + map.weatherManager.curWeather?.defName
   + " conditions=" + string.Join(",", map.gameConditionManager.ActiveConditions.Select(c => c.def.defName).OrderBy(x => x, StringComparer.Ordinal))
   + " ids=" + QaFeatures.Counters();
  Log.Message(text);
 }

 static string Group(Thing t) =>
  t is Plant ? "Plant" : t.def.mineable || t.def.building?.isNaturalRock == true ? "Rock" : t is Filth ? "Filth" : t is Pawn ? "Pawn" : t is Corpse ? "Corpse"
  : t is Fire ? "Fire" : t.def.category.ToString();

 static string Describe(Thing t) {
  string text = t.thingIDNumber + ":" + t.def.defName + "@" + t.Position.x + "," + t.Position.z + "x" + t.stackCount + "hp" + t.HitPoints;
  if (t is Filth f) text += "th" + f.thickness;
  if (t is Fire fire) text += "fs" + fire.fireSize.ToString("R", CultureInfo.InvariantCulture);
  return text;
 }

 static string Hash(string s) {
  unchecked {
   uint h = 2166136261;
   foreach (char c in s) { h ^= c; h *= 16777619; }
   return h.ToString("X8", CultureInfo.InvariantCulture);
  }
 }

 // ---- the driver (guest, real time) ----
 static int index = -1, startTick, resyncsAtStart, resyncsAtSetup, lastTick;
 static float at, stalledSince;
 static bool resent;
 static bool FocusedInstall(PlanStep step) => step.Check == "s-install-race" && GenCommandLine.CommandLineArgPassed("rimcoopqafocused");
 static string phase = "";
 static readonly Dictionary<string, List<string>> problems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
 static readonly Dictionary<string, int> stepCount = new Dictionary<string, int>(StringComparer.Ordinal);

 /// <summary>Called every frame by the probe on the guest; true when every scenario has run.</summary>
 internal static bool Step(float now, Action<string, bool, string> check) {
  if (index < 0) {
   // The cheat list is read from the loaded game.
   if (Current.ProgramState != ProgramState.Playing || Find.CurrentMap == null) return false;
   index = 0; phase = "setup"; at = now;
   Log.Message("[RimCoop QA CMD] scenarios: " + Plan.Count + " steps in " + CheckNames.Count() + " scenarios");
  }
  if (!Session.QaGuestReady || Current.Game == null) return false;
  if (index >= Plan.Count) return true;
  var s = Plan[index];
  var tm = Find.TickManager;
  switch (phase) {
   case "setup":
    Log.ResetMessageCount();
    if (s.Command.Length == 0) { Report(s.Check, check, "nothing in this pack"); index++; return false; }
    if (FocusedInstall(s)) Session.SendNativeSpeed(0);
    resyncsAtSetup = Session.QaResyncs;
    DialogSync.SubmitQa("scen:run:" + s.Command);
    phase = "wait-setup"; at = now; resent = false;
    return false;
   case "wait-setup":
    if (!applied.Contains(s.Command)) {
     // A resync in progress can swallow the command: ask once more, then give up.
     if (now - at > 30f && !resent) { resent = true; Log.Message("[RimCoop QA SCEN] setup " + s.Command + " not seen after 30 s, sending it again"); DialogSync.SubmitQa("scen:run:" + s.Command); }
     if (now - at > 90f) { Problem(s.Check, s.Command + ": setup never ran"); phase = "cleanup"; at = now; }
     return false;
    }
    if (FocusedInstall(s) && !errors.ContainsKey(s.Command)) {
     Session.GuestRequestResync("QA install blueprint checkpoint");
     phase = "install-reload"; at = now;
     return false;
    }
    goto case "start-run";
   case "start-run":
    startTick = tm.TicksGame; lastTick = startTick; resyncsAtStart = Session.QaResyncs; stalledSince = now;
    Session.SendNativeSpeed(3);
    phase = "run"; at = now;
    Log.Message("[RimCoop QA SCEN] run " + s.Command + " from tick " + startTick + " for " + s.Ticks + " ticks");
    return false;
   case "run": {
    if (tm.TicksGame != lastTick) { lastTick = tm.TicksGame; stalledSince = now; }
    if (tm.CurTimeSpeed < TimeSpeed.Fast && now - at > 4f) { Session.SendNativeSpeed(3); at = now; }
    if (now - stalledSince > 30f) {
     string windows = string.Join(", ", Find.WindowStack.Windows.Select(w => w.GetType().Name + (w.forcePause ? "(pause)" : "")));
     Problem(s.Check, s.Command + ": the game stopped at tick " + tm.TicksGame + " (windows: " + windows + ")");
     foreach (var w in Find.WindowStack.Windows.Where(w => w.forcePause).ToList()) w.Close(false);
     stalledSince = now;
     if (now - at > 120f) { phase = "state"; at = now; }
     return false;
    }
    if (tm.TicksGame < startTick + s.Ticks) return false;
    phase = "state"; at = now;
    return false;
   }
   case "state":
    Session.SendNativeSpeed(1);
    DialogSync.SubmitQa("scen:state:" + s.Command);
    phase = "settle"; at = now;
    return false;
   case "settle":
    // Give the host's digest check of the last ticks time to arrive before counting resyncs.
    if (now - at < 4f) return false;
    int resyncs = Session.QaResyncs - resyncsAtStart;
    // The forced tick error repairs itself while the command is still being set up, before the run begins.
    if (s.Command == "tickfault:1") resyncs = Session.QaResyncs - resyncsAtSetup;
    if (resyncs != (s.Command == "tickfault:1" ? 1 : 0)) Problem(s.Check, s.Command + ": " + resyncs + " resync(s) between tick " + startTick + " and " + tm.TicksGame + (string.IsNullOrEmpty(Session.SyncWarning) ? "" : " (" + Session.SyncWarning + ")"));
    if (errors.TryGetValue(s.Command, out string? err)) Problem(s.Check, s.Command + ": " + err);
    stepCount[s.Check] = (stepCount.TryGetValue(s.Check, out int n) ? n : 0) + 1;
    Log.Message("[RimCoop QA SCEN] done " + s.Command + " ticks " + startTick + "-" + tm.TicksGame + " resyncs " + resyncs);
    phase = "cleanup"; at = now;
    return false;
   case "install-reload":
    if (Session.QaCheckpointRevision > installCheckpoint) {
     DialogSync.SubmitQa("scen:install-checkpoint");
     phase = "install-verify"; at = now;
    } else if (now - at > 120f) {
     Problem(s.Check, "no new checkpoint loaded for the replacement blueprint");
     phase = "start-run";
    }
    return false;
   case "install-verify":
    if (!observedInstallCheckpoint && now - at <= 30f) return false;
    if (!observedInstallCheckpoint) Problem(s.Check, "the checkpoint verification command did not run");
    else if (errors.TryGetValue(s.Check, out string? checkpointError)) Problem(s.Check, checkpointError);
    phase = "start-run";
    return false;
   case "cleanup":
    DialogSync.SubmitQa("scen:cleanup");
    phase = "next"; at = now;
    return false;
   case "next":
    if (now - at < 2.5f) return false;
    bool last = index + 1 >= Plan.Count || Plan[index + 1].Check != s.Check;
    if (last) Report(s.Check, check, null);
    index++; phase = "setup"; at = now;
    return false;
  }
  return false;
 }

 static void Problem(string check, string text) {
  if (!problems.TryGetValue(check, out var list)) problems[check] = list = new List<string>();
  list.Add(text);
  Log.Warning("[RimCoop QA SCEN] " + check + " problem: " + text);
 }

 static void Report(string name, Action<string, bool, string> check, string? note) {
  problems.TryGetValue(name, out var list);
  int steps = stepCount.TryGetValue(name, out int n) ? n : 0;
  check(name, list == null || list.Count == 0, note ?? (list == null || list.Count == 0 ? steps + " step(s), no resyncs" : string.Join(" | ", list.Take(4))));
 }
}
}
#endif
