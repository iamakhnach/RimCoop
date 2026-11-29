#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using RimCoop.Core;
using RimWorld;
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

 internal static readonly string[] Packs = { "core", "royalty", "ideology", "biotech", "anomaly", "odyssey" };
 internal static readonly string[] Sweeps = { "incidents", "conditions", "creatures", "buildings", "items", "abilities" };
 static readonly string[] Handmade = {
  "s-fire", "s-explosion", "s-blood", "s-filth", "s-raid", "s-predator", "s-disease", "s-mental",
  "s-lightning", "s-crops", "s-tame-hunt", "s-mechanitor", "s-babies", "s-slaves",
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
   steps.Add(new PlanStep { Check = name, Command = name, Ticks = name == "s-raid" || name == "s-crops" ? 2500 : 1500 });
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

 static Map Map => Find.Maps.Where(m => m.IsPlayerHome).OrderBy(m => m.uniqueID).FirstOrDefault() ?? Find.CurrentMap;
 static List<Pawn> Colonists => Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).ToList();
 static IntVec3 Center => Colonists.FirstOrDefault()?.Position ?? Map.Center;

 static string PackageId(string pack) => pack == "core" ? "ludeon.rimworld" : "ludeon.rimworld." + pack;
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
  if (what == "cleanup") { Cleanup(); return null; }
  if (what.StartsWith("state:", StringComparison.Ordinal)) { LogState(what.Substring(6)); return null; }
  if (!what.StartsWith("run:", StringComparison.Ordinal)) return "Unknown QA scenario command " + what;
  string step = what.Substring(4);
  if (!applied.Add(step)) return null;
  try {
   string? error = step.StartsWith("sweep:", StringComparison.Ordinal) ? Sweep(step.Substring(6)) : Handmade1(step);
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
  throw new Exception("no free " + w + "x" + h + " space near " + near);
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
    var plant = Def("Plant_Rice") ?? Def("Plant_Potato") ?? throw new Exception("no crop");
    var cell = FreeCell(near, 6, 5, 4f, 30f);
    var zone = new Zone_Growing(map.zoneManager);
    map.zoneManager.RegisterZone(zone);
    for (int x = 0; x < 6; x++) for (int z = 0; z < 5; z++) {
     var c = cell + new IntVec3(x, 0, z);
     if (!PlantUtility.GrowthSeasonNow(map, plant) || c.GetTerrain(map).fertility <= 0f) continue;
     zone.AddCell(c);
     if (z < 3) { var p = (Plant)ThingMaker.MakeThing(plant); p.Growth = z == 0 ? 1f : 0.5f; GenSpawn.Spawn(p, c, map); }
    }
    if (zone.Cells.Count == 0) { zone.Delete(); return "no fertile cells in season near the colony"; }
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
 static int index = -1, startTick, resyncsAtStart, lastTick;
 static float at, stalledSince;
 static bool resent;
 static string phase = "";
 static readonly Dictionary<string, List<string>> problems = new Dictionary<string, List<string>>(StringComparer.Ordinal);
 static readonly Dictionary<string, int> stepCount = new Dictionary<string, int>(StringComparer.Ordinal);

 /// <summary>Called every frame by the probe on the guest; true when every scenario has run.</summary>
 internal static bool Step(float now, Action<string, bool, string> check) {
  if (index < 0) {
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
    if (resyncs > 0) Problem(s.Check, s.Command + ": " + resyncs + " resync(s) between tick " + startTick + " and " + tm.TicksGame + (string.IsNullOrEmpty(Session.SyncWarning) ? "" : " (" + Session.SyncWarning + ")"));
    if (errors.TryGetValue(s.Command, out string? err)) Problem(s.Check, s.Command + ": " + err);
    stepCount[s.Check] = (stepCount.TryGetValue(s.Check, out int n) ? n : 0) + 1;
    Log.Message("[RimCoop QA SCEN] done " + s.Command + " ticks " + startTick + "-" + tm.TicksGame + " resyncs " + resyncs);
    phase = "cleanup"; at = now;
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
