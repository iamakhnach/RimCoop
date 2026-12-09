#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace RimCoop {

/// <summary>Paired Odyssey regression. The host drives native entry points. Fixture mutations and
/// assertions run at a common lockstep tick, and the runner compares both logs.</summary>
internal static class QaGravship {
 const string Prefix = "[RimCoop QA GRAVSHIP] ";
 static readonly bool enabled = GenCommandLine.CommandLineArgPassed("rimcoopqagravship");
 static readonly Ship[] ships = { new Ship(), new Ship() };
 static Map? origin;
 static PlanetTile destination;
 static int stage, rotations;
 static float progressAt;
 static string waiting = "join";
 static string seen = "";
 static bool failed;
 static IntVec3 placed;
 static int markerId;
 static bool guestTried;
 static readonly string[] ritualOptions = { "-", "-" };

 sealed class Ship {
  internal int EngineId, ConsoleId, TankId, CargoId, PilotId;
  internal float FuelBefore;
  internal Building_GravEngine? Engine => EditAddress.FindThing(EngineId) as Building_GravEngine;
  internal Thing Console => EditAddress.FindThing(ConsoleId) ?? throw new InvalidOperationException("console missing");
  internal Pawn Pilot => (Pawn)(EditAddress.FindThing(PilotId) ?? throw new InvalidOperationException("pilot missing"));
 }

 internal static void Update() {
  if (!enabled || failed || stage == 99 || Current.ProgramState != ProgramState.Playing) return;
  if (progressAt == 0) progressAt = Time.realtimeSinceStartup;
  try {
   if (Session.Hosting) {
    if (Time.realtimeSinceStartup - progressAt > 100f) throw new TimeoutException(waiting + " | " + string.Join(" ", ships.Select(x => x.Engine is { } e ? $"fuel={e.TotalFuel} range={e.MaxLaunchDistance} facilities={e.GravshipComponents.Count} thrusters={e.GravshipComponents.Count(c => c.parent.TryGetComp<CompGravshipThruster>() != null)} substructure={e.ValidSubstructure.Count} launchInfo={e.launchInfo != null} cooldown={e.cooldownCompleteTick}" : "away")));
    if (!Session.LockstepActive || !Session.GravshipParticipants().Any() || LongEventHandler.AnyEventNowOrWaiting) return;
    Prefs.GravshipCutscenes = false;
    Drive();
   } else if (Session.LockstepInputActive) {
    Prefs.GravshipCutscenes = false;
    if (!guestTried && seen == "fixture") {
     guestTried = true;
     var ship = ships[0];
     var engine = ship.Engine!;
     ship.FuelBefore = engine.TotalFuel;
     bool localLaunch = false;
     using (NativeInputEvent.Simulate()) {
      GravshipUtility.PreLaunchConfirmation(engine, () => localLaunch = true);
      GravshipSync.CaptureLaunch(engine, destination);
     }
     Require(!localLaunch && engine.Spawned && engine.TotalFuel == ship.FuelBefore,
      $"guest launch mutated the ship: callback={localLaunch} spawned={engine.Spawned} fuel={engine.TotalFuel.ToString("R", CultureInfo.InvariantCulture)} expected={ship.FuelBefore.ToString("R", CultureInfo.InvariantCulture)}");
     Submit(DialogSync.Op.GravLaunch, engine.Map, engine.thingIDNumber, WorldTargets.Encode(new GlobalTargetInfo(destination)));
     DialogSync.SubmitQa("gravqa:guest-denied");
    }
   }
  } catch (Exception e) { Fail(e); }
 }

 static void Next(int next, string description) {
  stage = next;
  waiting = description;
  progressAt = Time.realtimeSinceStartup;
 }

 static void Drive() {
  var a = ships[0];
  var b = ships[1];
  switch (stage) {
   case 0:
    DialogSync.SubmitQa("gravqa:fixture");
    Next(1, "fixture and guest launch rejection");
    break;
   case 1 when seen == "guest-denied":
    DialogSync.SubmitQa("gravqa:launch-rejections");
    Next(2, "launch validation");
    break;
   case 2 when seen == "launch-rejections" && Ready(a):
    StartRitual(a, false);
    Next(3, "launch ritual A");
    break;
   case 3 when a.Engine?.launchInfo != null:
    DialogSync.SubmitQa("gravqa:ritual-a");
    Next(4, "ritual result A");
    break;
   case 4 when seen == "ritual-a" && Ready(a):
    Launch(a, destination);
    Next(5, "ship A arrival on a fresh map");
    break;
   case 5 when Idle && MarkerFor(a):
    DialogSync.SubmitQa("gravqa:arrival-a");
    Next(6, "first landing marker");
    break;
   case 6 when seen == "arrival-a":
    BeginPlacement(a);
    Next(7, "ship A placement and rotations");
    break;
   case 7 when PlacementApplied():
    if (++rotations < 4) Place(rotations);
    else {
     DialogSync.SubmitQa("gravqa:move-rejections");
     Next(8, "invalid and stale landing commands");
    }
    break;
   case 8 when seen == "move-rejections":
    Land();
    Next(9, "ship A touchdown");
    break;
   case 9 when Landed(a, destination):
    DialogSync.SubmitQa("gravqa:landed-a");
    Next(10, "ship A manifest");
    break;
   case 10 when seen == "landed-a":
    // The launch ritual takes every colonist of the map as a spectator, so B's first pilot has flown away with A.
    DialogSync.SubmitQa("gravqa:pilot-b");
    Next(98, "a new pilot for ship B");
    break;
   case 98 when seen == "pilot-b":
    StartRitual(b, true);
    Next(11, "launch ritual B");
    break;
   case 11 when b.Engine?.launchInfo != null:
    DialogSync.SubmitQa("gravqa:ritual-b");
    Next(12, "ritual result B");
    break;
   case 12 when seen == "ritual-b" && Ready(b):
    Launch(b, destination);
    Next(13, "ship B arrival on the map occupied by A");
    break;
   case 13 when Idle && MarkerFor(b):
    DialogSync.SubmitQa("gravqa:arrival-b");
    Next(14, "ship B marker on existing map");
    break;
   case 14 when seen == "arrival-b":
    BeginPlacement(b);
    Next(15, "ship B placement");
    break;
   case 15 when PlacementApplied():
    Land();
    Next(16, "ship B touchdown");
    break;
   case 16 when Landed(b, destination):
    DialogSync.SubmitQa("gravqa:both-landed");
    Next(17, "both ships on one map");
    break;
   case 17 when seen == "both-landed":
    DialogSync.SubmitQa("gravqa:rearm");
    Next(18, "contention fixture");
    break;
   case 18 when seen == "rearm" && Ready(a) && Ready(b) && Find.CurrentMap == a.Engine!.Map && Time.realtimeSinceStartup - progressAt > 4f:
    Launch(a, origin!.Tile);
    Next(19, "first ship awaiting landing during contention");
    break;
   case 19 when Idle && MarkerFor(a) && Find.GravshipController.landingMap != null && Find.CurrentGravship != null:
    markerId = GravshipSync.Marker!.thingIDNumber;
    Launch(b, origin!.Tile);
    DialogSync.SubmitQa("gravqa:contention");
    Next(20, "second launch while first landing is pending");
    break;
   case 20 when seen == "contention":
    using (NativeInputEvent.Simulate()) AccessTools.Method(typeof(WorldComponent_GravshipController), "AbortLanding").Invoke(Find.GravshipController, null);
    Next(21, "replacement landing area after abort");
    break;
   case 21 when Idle && MarkerFor(a) && Find.CurrentGravship != null && GravshipSync.Marker!.thingIDNumber != markerId:
    DialogSync.SubmitQa("gravqa:abort");
    Next(22, "abort preserves ship identity");
    break;
   case 22 when seen == "abort":
    BeginPlacement(a);
    Next(23, "placement on the replacement map");
    break;
   case 23 when PlacementApplied():
    Land();
    Next(24, "touchdown after abort");
    break;
   case 24 when Idle && GravshipSync.Marker == null && a.Engine?.Spawned == true:
    DialogSync.SubmitQa("gravqa:done");
    Next(25, "final ship manifests");
    break;
   case 25 when seen == "done":
    stage = 99;
    break;
  }
 }

 // The engine counts fuel, thrust and substructure lazily, a few ticks after a change.
 static bool Ready(Ship ship) => ship.Engine is { } e && e.TotalFuel > 0 && e.MaxLaunchDistance > 0 && e.ValidSubstructure.Count > 0 &&
  e.GravshipComponents.Any(c => c.parent.TryGetComp<CompGravshipThruster>() != null);
 static bool Idle => !GravshipCutscene.Running && !WorldComponent_GravshipController.CutsceneInProgress;
 static bool MarkerFor(Ship ship) => GravshipSync.Marker?.gravship.Engine.thingIDNumber == ship.EngineId;
 static bool Landed(Ship ship, PlanetTile tile) => Idle && GravshipSync.Marker == null && ship.Engine is { Spawned: true } engine && engine.Map.Tile == tile;
 static bool PlacementApplied() => GravshipSync.Marker is { Spawned: true } marker &&
  marker.Position == placed && marker.GravshipRotation.AsInt == rotations;

 static void StartRitual(Ship ship, bool board) {
  var pawn = ship.Pilot;
  var ritual = (Precept_Ritual)pawn.Ideo.GetPrecept(PreceptDefOf.GravshipLaunch);
  var behavior = (RitualBehaviorWorker_GravshipLaunch)ritual.behavior;
  var counters = UiIdCounters.Take();
  try {
   using (NativeInputEvent.Simulate()) {
    ritual.ShowRitualBeginWindow(ship.Console, null, pawn);
    var dialog = Find.WindowStack.WindowOfType<Dialog_BeginRitual>() ?? throw new InvalidOperationException("launch ritual dialog missing");
    behavior.forceVisitorsToLeave = board;
    behavior.boardColonyAnimals = board;
    behavior.boardColonyMechs = board;
    var blockers = (IEnumerable<string>)AccessTools.Method(typeof(Dialog_BeginRitual), "BlockingIssues").Invoke(dialog, null);
    Require(!blockers.Any(), "ritual blocked: " + string.Join(", ", blockers) +
     $" | pilot={pawn.LabelShort} map={pawn.Map?.uniqueID} pos={pawn.Position} spawned={pawn.Spawned} downed={pawn.Downed} drafted={pawn.Drafted} job={pawn.CurJobDef?.defName} console={ship.Console.Position} skill={pawn.GetStatValue(StatDefOf.PilotingAbility)} dead={pawn.Dead}");
    AccessTools.Method(typeof(Dialog_BeginRitual), "Start").Invoke(dialog, null);
    dialog.Close(false);
   }
  } finally { UiIdCounters.Restore(counters); }
 }

 static void Launch(Ship ship, PlanetTile tile) {
  var engine = ship.Engine ?? throw new InvalidOperationException("engine missing");
  float fuel = engine.TotalFuel;
  Require(fuel > 0 && engine.MaxLaunchDistance > 0 && engine.ValidSubstructure.Count > 0, "ship lacks fuel, thrust or substructure");
  bool invokedLocally = false;
  using (NativeInputEvent.Simulate())
  {
   SettlementProximityGoodwillUtility.CheckConfirmSettle(tile, () => invokedLocally = true, null, engine);
   // A destination near another faction's settlement asks for confirmation first; the player would press "yes".
   var box = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
   if (box != null) { box.buttonAAction?.Invoke(); box.Close(false); }
  }
  Require(!invokedLocally && engine.TotalFuel == fuel, "confirmation mutated fuel before lockstep");
 }

 static void BeginPlacement(Ship ship) {
  Require(MarkerFor(ship), "wrong ship in landing marker");
  rotations = 0;
  Place(rotations);
 }

 static void Place(int rotation) {
  var marker = GravshipSync.Marker!;
  var map = GravshipSync.LandingMap!;
  var designator = new Designator_MoveGravship(map, marker);
  var previous = marker.GravshipRotation;
  try {
   marker.GravshipRotation = new Rot4(rotation);
   placed = MapContext.Run(map, () => CellRect.CenteredOn(map.Center, 65).Cells
    .Where(c => c.DistanceToSquared(map.Center) > 400 && c != marker.Position)
    .Where(c => map.listerBuildings.AllBuildingsColonistOfClass<Building_GravEngine>().All(e => e.Position.DistanceToSquared(c) > 900))
    // Close to the middle of the map: next to an edge the thruster's exhaust is blocked and the ship has no range.
    .OrderBy(c => c.DistanceToSquared(map.Center))
    .First(c => designator.CanDesignateCell(c).Accepted));
   using (NativeInputEvent.Simulate()) Require(GravshipSync.CaptureMove(designator, placed), "placement was not captured");
  } finally { marker.GravshipRotation = previous; }
 }

 static void Land() {
  using (NativeInputEvent.Simulate()) GravshipSync.Marker!.BeginLanding(Find.GravshipController);
 }

 static void Submit(DialogSync.Op op, Map map, int id, string option) =>
  Session.SubmitLockstep(ActionKind.Dialog, id, value: (int)op, mapId: map.uniqueID.ToString(), option: option);

 static void Require(bool condition, string message) {
  if (!condition) throw new InvalidOperationException(message);
 }

 static void Fail(Exception e) {
  failed = true;
  Log.Error(Prefix + "FAIL " + waiting + ": " + e);
 }

 internal static string? Apply(Intent command) {
  if (!enabled) return "Gravship QA disabled";
  string check = command.Option.Substring("gravqa:".Length);
  try {
   if (check == "guest-denied") Require(!Session.IsHostScope(command.Scope), "guest check sent by host");
   else Require(Session.IsHostScope(command.Scope), "host check sent by guest");
   Check(check, command.Scope);
   seen = check;
   Log.Message(Prefix + "STATE " + check + " tick=" + Find.TickManager.TicksGame + " " + Snapshot());
   if (check == "done") Log.Message(Prefix + "DONE");
   return null;
  } catch (Exception e) { Fail(e); return e.Message; }
 }

 static void Check(string check, string scope) {
  var a = ships[0];
  var b = ships[1];
  switch (check) {
   case "fixture": Build(); break;
   case "guest-denied":
    // The engine counts its tanks only after the first tick, so the fixture's value is refreshed here on both peers.
    foreach (var ship in ships) {
     ship.FuelBefore = ship.Engine!.TotalFuel;
    }
    Require(GravshipSync.ApplyLaunch(LaunchIntent(a, scope, destination)) == CoopUi.T("GravHostLaunches"), "guest launch accepted");
    Require(Idle && GravshipSync.Marker == null && a.Engine?.TotalFuel == a.FuelBefore, "guest launch changed shared state");
    break;
   case "launch-rejections":
    CheckLaunchRejections(a, scope);
    Stand(a);
    break;
   case "ritual-a": a.FuelBefore = a.Engine!.TotalFuel; CheckRitual(a, false); break;
   case "ritual-b": b.FuelBefore = b.Engine!.TotalFuel; CheckRitual(b, true); break;
   case "arrival-a":
    Require(MarkerFor(a) && GravshipSync.LandingMap?.Tile == destination && origin!.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor), "incorrect fresh map, ship or origin");
    // Vanilla draws launch fuel from tanks across the map, so B may lose fuel here. Both peers must agree (snapshot).
    Require(b.Engine?.Spawned == true && b.Engine.Map == origin, "A's liftoff removed B");
    b.FuelBefore = b.Engine.TotalFuel;
    break;
   case "move-rejections": CheckMoveRejections(scope); break;
   case "landed-a": CheckManifest(a, destination, true); break;
   case "pilot-b":
    NewPilot(b);
    Stand(b);
    // Fuel is pooled per map and A's flight cost depends on the random destination, so B's tank is topped up.
    foreach (var ship in ships) {
     var tank = EditAddress.FindThing(ship.TankId)!.TryGetComp<CompRefuelable>();
     tank.Refuel(tank.Props.fuelCapacity);
     ship.Engine!.ForceSubstructureDirty();
    }
    break;
   case "arrival-b":
    Require(MarkerFor(b) && a.Engine?.Map == GravshipSync.LandingMap, "B did not arrive on the map containing A");
    CheckManifest(a, destination, true);
    break;
   case "both-landed":
    // TotalFuel pools the tanks of every ship on a map, so with two ships on one map only the snapshot compares it.
    CheckManifest(a, destination, null);
    CheckManifest(b, destination, null);
    Require(a.Engine!.Position.DistanceToSquared(b.Engine!.Position) > 400, "ships overlapped after landing");
    break;
   case "rearm":
    // Both peers look at the map the ships stand on, as the players would; the capture bakes that map's sections.
    CameraJumper.TryJump(a.Engine!.Position, a.Engine.Map, CameraJumper.MovementMode.Cut);
    Spawn(a.Engine!.Map, "GravAnchor", CellRect.CenteredOn(a.Engine.Map.Center, 15).Cells.First(c => c.Standable(a.Engine.Map) && c.GetEdifice(a.Engine.Map) == null));
    foreach (var ship in ships) {
     ship.Engine!.cooldownCompleteTick = -1;
     ship.Engine.launchInfo = new LaunchInfo { quality = 1f };
     var tank = EditAddress.FindThing(ship.TankId)!.TryGetComp<CompRefuelable>();
     tank.Refuel(tank.Props.fuelCapacity);
     ship.FuelBefore = ship.Engine.TotalFuel;
    }
    break;
   case "contention":
    Require(MarkerFor(a) && b.Engine?.Spawned == true && Idle,
     "launch of B displaced A's pending landing");
    Require(GravshipSync.ApplyLaunch(LaunchIntent(b, scope, origin!.Tile)) == CoopUi.T("GravOtherShipFlying"), "second ship launched while the first one was flying");
    break;
   case "abort":
    Require(MarkerFor(a) && GravshipSync.LandingMap?.Tile != origin!.Tile && b.Engine?.Map.Tile == destination, "abort lost A or moved B");
    break;
   case "done":
    CheckManifest(a, a.Engine!.Map.Tile, null, checkPilot: false, checkCooldown: false);
    CheckManifest(b, destination, null, checkCooldown: false);
    break;
   default: throw new InvalidOperationException("Unknown gravship check: " + check);
  }
 }

 static Intent LaunchIntent(Ship ship, string scope, PlanetTile tile) => new Intent {
  Scope = scope, Pawn = ship.EngineId, Map = ship.Engine!.Map.uniqueID.ToString(),
  Option = WorldTargets.Encode(new GlobalTargetInfo(tile))
 };

 static void CheckLaunchRejections(Ship ship, string scope) {
  var engine = ship.Engine!;
  float fuelAtStart = engine.TotalFuel;
  var command = LaunchIntent(ship, scope, destination);
  string invalid = CoopUi.T("GravDestinationInvalid");
  Require(GravshipSync.ApplyLaunch(command) == invalid, "launch without ritual accepted");
  engine.launchInfo = new LaunchInfo { quality = 1f };
  try {
   engine.cooldownCompleteTick = GenTicks.TicksGame + 600;
   Require(GravshipSync.ApplyLaunch(command) == invalid, "launch during cooldown accepted");
   engine.cooldownCompleteTick = -1;
   // The engine keeps 200 fuel of its own, so an empty tank is not "no fuel". Out of range or too costly is the real limit.
   var far = FarTile(engine);
   var farCommand = LaunchIntent(ship, command.Scope, far);
   var tooFar = GravshipSync.ApplyLaunch(farCommand);
   Require(tooFar == invalid, "launch beyond range or fuel accepted: " + (tooFar ?? "null"));
   command.Pawn = -1;
   Require(GravshipSync.ApplyLaunch(command) == "The target no longer exists", "stale engine accepted");
   command.Pawn = ship.EngineId;
   command.Map = "-1";
   Require(GravshipSync.ApplyLaunch(command) == "The target no longer exists", "wrong source map accepted");
   Require(engine.Spawned && engine.TotalFuel == fuelAtStart && Idle, "rejected launch mutated ship");
  } finally { engine.launchInfo = null; engine.cooldownCompleteTick = -1; }
 }

 static Pawn GeneratePilot(Map map, IntVec3 near) {
  Pawn? pilot = null;
  for (int i = 0; i < 40 && pilot == null; i++) {
   var candidate = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true));
   if (!StatDefOf.PilotingAbility.Worker.IsDisabledFor(candidate)) pilot = candidate;
  }
  Require(pilot != null, "no pilot could be generated");
  GenSpawn.Spawn(pilot!, CellFinder.RandomClosewalkCellNear(near, map, 4), map);
  return pilot!;
 }

 // The ritual needs its pilot at the console; colonists wander, so the fixture puts the pilot back there on both peers.
 static void Stand(Ship ship) {
  var pilot = ship.Pilot;
  var cell = ship.Console.Position + new IntVec3(0, 0, 2);
  if (pilot.Position == cell) return;
  pilot.jobs.StopAll();
  pilot.Position = cell;
  pilot.Notify_Teleported(true, true);
 }

 static void NewPilot(Ship ship) {
  var map = origin!;
  Require(!map.mapPawns.FreeColonistsSpawned.Any(p => p.thingIDNumber == ship.PilotId), "B's first pilot did not leave with A");
  ship.PilotId = GeneratePilot(map, ship.Console.Position).thingIDNumber;
 }

 static PlanetTile FarTile(Building_GravEngine engine) {
  int count = Find.WorldGrid.TilesCount;
  for (int i = 0; i < count; i += 53) {
   var tile = new PlanetTile(i, engine.Map.Tile.Layer);
   if (!tile.Valid || Find.World.Impassable(tile)) continue;
   if (GravshipUtility.TryGetPathFuelCost(engine.Map.Tile, tile, out float cost, out int distance, 10f, engine.FuelUseageFactor) &&
       (cost > engine.TotalFuel || distance > engine.MaxLaunchDistance / tile.Layer.Def.rangeDistanceFactor)) return tile;
  }
  throw new InvalidOperationException("no tile beyond the ship's range found");
 }

 static void CheckMoveRejections(string scope) {
  var marker = GravshipSync.Marker!;
  var position = marker.Position;
  int rot = marker.GravshipRotation.AsInt;
  var command = new Intent { Scope = scope, Pawn = marker.thingIDNumber, Map = marker.Map.uniqueID.ToString(), X = -1, Z = position.z, Option = rot.ToString() };
  Require(GravshipSync.ApplyMove(command) != null, "off-map move accepted");
  command.X = position.x;
  command.Option = "4";
  Require(GravshipSync.ApplyMove(command) != null, "invalid rotation accepted");
  command.Option = rot.ToString();
  command.Pawn = -1;
  Require(GravshipSync.ApplyMove(command) != null && GravshipSync.ApplyLand(command) != null, "stale marker accepted");
  command.Pawn = marker.thingIDNumber;
  command.Scope = "QA guest";
  Require(GravshipSync.ApplyMove(command) == CoopUi.T("GravHostPlaces") &&
   GravshipSync.ApplyLand(command) == CoopUi.T("GravHostPlaces") &&
   GravshipSync.ApplyAbort(command) == CoopUi.T("GravHostPlaces"), "guest controlled landing");
  Require(marker.Position == position && marker.GravshipRotation.AsInt == rot && Idle, "rejected commands changed placement");
 }

 static void CheckRitual(Ship ship, bool board) {
  var info = ship.Engine!.launchInfo;
  Require(info?.pilot?.thingIDNumber == ship.PilotId && info.quality >= 0f, "ritual did not assign its pilot and launch quality");
  var behavior = (RitualBehaviorWorker_GravshipLaunch)((Precept_Ritual)ship.Pilot.Ideo.GetPrecept(PreceptDefOf.GravshipLaunch)).behavior;
  // Vanilla may reset these options when the ritual ends, so the value is not compared with the request here.
  // It goes into the snapshot instead, and the runner requires the host and the guest to hold the same one.
  ritualOptions[ship == ships[0] ? 0 : 1] = $"{(behavior.boardColonyAnimals ? 1 : 0)}{(behavior.boardColonyMechs ? 1 : 0)}{(behavior.forceVisitorsToLeave ? 1 : 0)}";
  Require(ship.Engine.pawnsToBoard == null && ship.Engine.pawnsToLeave == null, "ritual did not clean up boarding orders");
 }

 static void CheckManifest(Ship ship, PlanetTile tile, bool? spentFuel, bool checkPilot = true, bool checkCooldown = true) {
  var engine = ship.Engine!;
  Require(engine.Spawned && engine.Map.Tile == tile && engine.ValidSubstructure.Count > 0, "engine or substructure missing");
  if (spentFuel is bool spent) Require(spent ? engine.TotalFuel < ship.FuelBefore : engine.TotalFuel == ship.FuelBefore, "unexpected fuel after flight");
  if (checkCooldown) Require(engine.cooldownCompleteTick > GenTicks.TicksGame, "launch cooldown missing");
  Require(ship.Console.Map == engine.Map && ship.Console.TryGetComp<CompPilotConsole>().engine == engine, "console linked to wrong ship");
  var cargo = EditAddress.FindThing(ship.CargoId);
  Require(cargo?.Map == engine.Map && cargo.stackCount == 17 && engine.ValidSubstructure.Contains(cargo.Position), $"cargo missing, changed, or on wrong ship: map={cargo?.Map?.uniqueID} expectedMap={engine.Map.uniqueID} stack={cargo?.stackCount} pos={cargo?.Position} spawned={cargo?.Spawned} holder={cargo?.ParentHolder} inShip={(cargo != null && engine.ValidSubstructure.Contains(cargo.Position))}");
  if (checkPilot) Require(ship.Pilot.Map == engine.Map && engine.ValidSubstructure.Contains(ship.Pilot.Position), "pilot not on own ship");
 }

 static void Build() {
  Require(ModsConfig.OdysseyActive, "Odyssey DLC is required");
  origin = Find.AnyPlayerHomeMap;
  Require(origin != null, "initial map missing");
  var map = origin!;
  var neighbors = new List<PlanetTile>();
  Find.WorldGrid.GetTileNeighbors(map.Tile, neighbors);
  destination = neighbors.First(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t) &&
   TileFinder.IsValidTileForNewSettlement(t, new StringBuilder(), forGravship: true));
  var pilots = map.mapPawns.FreeColonistsSpawned.Where(p => !StatDefOf.PilotingAbility.Worker.IsDisabledFor(p))
   .OrderBy(p => p.thingIDNumber).Take(ships.Length).ToList();
  // The colony is random: when it has too few capable pilots, the fixture brings its own.
  while (pilots.Count < ships.Length) pilots.Add(GeneratePilot(map, map.Center));
  for (int i = 0; i < ships.Length; i++) {
   var ship = ships[i];
   var center = map.Center + new IntVec3(i == 0 ? -55 : 55, 0, 0);
   // The area behind the thruster is cleared too: rock, trees or a roof there leave the engine with no range.
   foreach (var cell in CellRect.FromLimits(center.x - 8, center.z - 22, center.x + 8, center.z + 8).Cells) {
    foreach (var thing in cell.GetThingList(map).Where(t => t is Building || t is Plant).ToList()) thing.Destroy();
    map.roofGrid.SetRoof(cell, null);
    if (cell.DistanceToSquared(center) <= 98 && Math.Abs(cell.x - center.x) <= 7 && Math.Abs(cell.z - center.z) <= 7)
     map.terrainGrid.SetTerrain(cell, TerrainDefOf.Substructure);
   }
   var engine = (Building_GravEngine)Spawn(map, "GravEngine", center);
   ship.EngineId = engine.thingIDNumber;
   ship.ConsoleId = Spawn(map, "PilotConsole", center + new IntVec3(4, 0, 0)).thingIDNumber;
   Spawn(map, "SmallThruster", center + new IntVec3(0, 0, -7));
   var tank = Spawn(map, "ChemfuelTank", center + new IntVec3(-4, 0, 0));
   ship.TankId = tank.thingIDNumber;
   var fuel = tank.TryGetComp<CompRefuelable>();
   fuel.Refuel(fuel.Props.fuelCapacity);
   var cargo = Spawn(map, i == 0 ? "Steel" : "Silver", center + new IntVec3(0, 0, 4));
   cargo.stackCount = 17;
   cargo.SetForbidden(true, false);
   ship.CargoId = cargo.thingIDNumber;
   ship.PilotId = pilots[i].thingIDNumber;
   engine.ForceSubstructureDirty();
   ship.FuelBefore = engine.TotalFuel;
  }
  var anchorCell = CellRect.CenteredOn(map.Center, 7).Cells.First(c => c.Standable(map) && c.GetEdifice(map) == null);
  Spawn(map, "GravAnchor", anchorCell);
 }

 static Thing Spawn(Map map, string name, IntVec3 cell) {
  var def = DefDatabase<ThingDef>.GetNamed(name);
  var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? GenStuff.DefaultStuffFor(def) : null);
  if (def.CanHaveFaction) thing.SetFactionDirect(Faction.OfPlayer);
  return GenSpawn.Spawn(thing, cell, map, Rot4.North);
 }

 static string Snapshot() {
  var marker = GravshipSync.Marker;
  return "ritual=" + ritualOptions[0] + "/" + ritualOptions[1] + " marker=" + (marker == null ? "-" : $"{marker.thingIDNumber}/{marker.gravship.Engine.thingIDNumber}/{marker.Position}/{marker.GravshipRotation.AsInt}") +
   " targetMap=" + (GravshipSync.LandingMap?.uniqueID.ToString() ?? "-") + " " + string.Join(" ", ships.Select(ship => {
    var engine = ship.Engine;
    return engine == null ? $"engine={ship.EngineId}/away" :
     $"engine={ship.EngineId}/{engine.Map?.uniqueID}/{engine.Position}/{engine.Rotation.AsInt}/fuel={engine.TotalFuel.ToString("R", CultureInfo.InvariantCulture)}/cooldown={engine.cooldownCompleteTick}/pilot={ship.PilotId}/cargo={ship.CargoId}";
   }));
 }
}
}
#endif
