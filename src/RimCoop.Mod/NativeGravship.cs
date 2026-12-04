using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>Odyssey gravship travel in co-op. The host confirms takeoff, picks the
/// destination and places the landing marker. Each peer applies the same shared commands.</summary>
internal static class GravshipSync {
 internal static bool Replaying;
 /// <summary>True while an abort replays, and while the long events it queued run: they generate the replacement landing map.</summary>
 internal static bool Aborting;
 internal static int AbortSeq;

 /// <summary>Only the host places, turns, lands or aborts the landing; guests watch the host's outline.</summary>
 internal static bool GuestRefused() {
  if (Session.Hosting || !Session.LockstepInputActive) return false;
  Messages.Message(CoopUi.T("GravHostPlaces"), MessageTypeDefOf.RejectInput, false);
  return true;
 }

 /// <summary>One gravship at a time: while a ship takes off, flies or waits for its landing spot, no other ship may launch.</summary>
 internal static bool ShipFlying => GravshipCutscene.Running || WorldComponent_GravshipController.CutsceneInProgress ||
  Marker != null || Find.GravshipController?.LandingAreaConfirmationInProgress == true;

 internal static bool RefuseWhileFlying() {
  if (!Session.LockstepInputActive || !ShipFlying) return false;
  Messages.Message(CoopUi.T("GravOtherShipFlying"), MessageTypeDefOf.RejectInput, false);
  return true;
 }

 internal static bool GuestInLockstep => !Session.Hosting && Session.LockstepInputActive;

 internal static bool FromPlayer => !Replaying && !Session.InSimulation && Session.LockstepInputActive && NativeInputEvent.IsPlayerInput();

 static readonly FieldInfo? markerField = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker");
 static readonly FieldInfo? moveMarker = AccessTools.Field(typeof(Designator_MoveGravship), "marker");

 static void Submit(DialogSync.Op op, Map? map, string option, int x = 0, int z = 0, int value2 = 0) {
  string mapId = (map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, value2, x, z, value: (int)op, mapId: mapId, option: option);
 }

 // ---- launch: the destination tile ----

 // The vanilla confirmation callback consumes fuel and clears trees before InitiateTakeoff.
 // Replace that callback at the confirmation API so these changes run only in the shared command.
 internal static void CaptureLaunch(Building_GravEngine engine, PlanetTile tile) {
  if (!Session.Hosting || !engine.Spawned || !tile.Valid) return;
  Submit(DialogSync.Op.GravLaunch, engine.Map, WorldTargets.Encode(new GlobalTargetInfo(tile)), value2: engine.thingIDNumber);
 }

 internal static string? ApplyLaunch(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostLaunches");
  if (ShipFlying) return CoopUi.T("GravOtherShipFlying");
  if (EditAddress.FindThing(c.Pawn) is not Building_GravEngine engine || !engine.Spawned
      || engine.Map.uniqueID.ToString() != c.Map || !WorldTargets.TryDecode(c.Option ?? "", out var target) || !target.Tile.Valid)
   return "The target no longer exists";
  if (engine.launchInfo == null || engine.ValidSubstructure.Count == 0 || engine.cooldownCompleteTick > GenTicks.TicksGame
      || engine.Map.generatorDef?.pocketMapProperties?.canLaunchGravship == false
      || !GravshipUtility.TryGetPathFuelCost(engine.Map.Tile, target.Tile, out float cost, out int distance, 10f, engine.FuelUseageFactor)
      || cost > engine.TotalFuel || distance > engine.MaxLaunchDistance / target.Tile.Layer.Def.rangeDistanceFactor
      || (!engine.HasSignalJammer && Find.WorldObjects.MapParentAt(target.Tile)?.RequiresSignalJammerToReach == true)
      || (target.Tile == engine.Map.Tile && !engine.Map.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor))
      || (Find.WorldObjects.MapParentAt(target.Tile)?.HasMap != true &&
          !TileFinder.IsValidTileForNewSettlement(target.Tile, new System.Text.StringBuilder(), forGravship: true)))
   return CoopUi.T("GravDestinationInvalid");

  GravshipCutscene.Start("takeoff");
  try {
   WorldComponent_GravshipController.DestroyTreesAroundSubstructure(engine.Map, engine.ValidSubstructure);
   // The clock is held until the cutscene ends, so no tick rebuilds the regions that the felled trees dirtied. The ship capture
   // then makes vacuum read rooms through dirty regions and fails with "Collection was modified".
   engine.Map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
   engine.ConsumeFuel(target.Tile);
   Find.GravshipController.InitiateTakeoff(engine, target.Tile);
  } catch (Exception e) {
   GravshipCutscene.Fail(e);
   return CoopUi.T("GravCutsceneFailed");
  }
  SoundDefOf.Gravship_Launch.PlayOneShotOnCamera();
  return null;
 }

 // ---- landing: place, rotate, confirm, abort ----

 internal static GravshipLandingMarker? Marker => Find.GravshipController is { } controller
  ? markerField?.GetValue(controller) as GravshipLandingMarker : null;

 internal static Map? LandingMap => Marker?.MapHeld ?? Find.GravshipController?.landingMap;

 internal static bool CaptureMove(Designator_MoveGravship designator, IntVec3 cell) {
  if (GuestRefused()) return true;
  var marker = moveMarker?.GetValue(designator) as GravshipLandingMarker ?? Marker;
  if (marker == null || marker.thingIDNumber <= 0) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  Submit(DialogSync.Op.GravMove, LandingMap, marker.GravshipRotation.AsInt.ToString(CultureInfo.InvariantCulture), cell.x, cell.z, marker.thingIDNumber);
  return true;
 }

 internal static string? ApplyMove(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  var marker = Marker;
  var map = LandingMap;
  if (marker == null || marker.thingIDNumber != c.Pawn || map == null || map.uniqueID.ToString() != c.Map)
   return "The target no longer exists";
  var cell = new IntVec3(c.X, 0, c.Z);
  if (!cell.InBounds(map) || !int.TryParse(c.Option, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rot) || rot < 0 || rot > 3)
   return "Cell is outside the map";
  var previousRotation = marker.GravshipRotation;
  marker.GravshipRotation = new Rot4(rot);
  var designator = new Designator_MoveGravship(map, marker);
  if (!MapContext.Run(map, () => designator.CanDesignateCell(cell)).Accepted) {
   marker.GravshipRotation = previousRotation;
   return CoopUi.T("GravDestinationInvalid");
  }
  // The actual placement is the native operation. Only the host's local landing tool is deselected.
  var previousTool = Find.DesignatorManager.SelectedDesignator;
  designator.DesignateSingleCell(cell);
  marker.GravshipRotation = new Rot4(rot);
  if (previousTool != null && previousTool is not Designator_MoveGravship)
   Find.DesignatorManager.Select(previousTool);
  return null;
 }

 internal static bool CaptureLand(GravshipLandingMarker marker) {
  if (GuestRefused()) return true;
  if (marker.thingIDNumber <= 0) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  pendingLand = marker;
  Submit(DialogSync.Op.GravLand, marker.Map, "", value2: marker.thingIDNumber);
  return true;
 }

 static GravshipLandingMarker? pendingLand;

 internal static void RestoreQueuedMarker(WorldComponent_GravshipController controller) {
  var marker = pendingLand;
  pendingLand = null;
  if (marker?.Spawned == true && Marker == null) markerField?.SetValue(controller, marker);
 }

 internal static string? ApplyLand(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  if (GravshipCutscene.Running || WorldComponent_GravshipController.CutsceneInProgress) return CoopUi.T("GravBusy");
  if (Marker is not GravshipLandingMarker marker || marker.thingIDNumber != c.Pawn || !marker.Spawned || marker.Map.uniqueID.ToString() != c.Map) return "The target no longer exists";
  var controller = Find.GravshipController;
  if (controller == null || markerField == null) return "The target no longer exists";
  GravshipCutscene.Start("landing");
  Replaying = true;
  try {
   marker.Map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
   marker.BeginLanding(controller);
   markerField.SetValue(controller, null);
  } catch (Exception e) {
   GravshipCutscene.Fail(e);
   return CoopUi.T("GravCutsceneFailed");
  } finally { Replaying = false; }
  return null;
 }

 internal static string? ApplyAbort(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  var controller = Find.GravshipController;
  if (controller == null || controller.landingMap == null || Marker == null || Find.CurrentGravship == null) return "The landing is no longer waiting";
  Replaying = true;
  Aborting = true;
  AbortSeq = 0;
  // The choice of the replacement tile happens inside this call, so the call itself is seeded as well.
  Session.EnterOutsideTick(Gen.HashCombineInt(Find.TickManager.TicksGame, 0x41425253));
  try { AccessTools.Method(typeof(WorldComponent_GravshipController), "AbortLanding").Invoke(controller, null); }
  finally {
   Session.ExitOutsideTick(); Replaying = false; Aborting = false;
   // DIAG-ABORT (temporary)
   CoopLog.Write("MOD", "DIAG abort tick=" + Find.TickManager.TicksGame + " " + string.Join(" ", typeof(WorldComponent_GravshipController).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(PlanetTile)).Select(f => f.Name + "=" + f.GetValue(controller))));
  }
  return null;
 }

 internal static void SubmitAbort() => Submit(DialogSync.Op.GravAbort, LandingMap, "");
}

[HarmonyPatch(typeof(GravshipUtility), "PreLaunchConfirmation")]
static class GravshipHostConfirmationPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() => !GravshipSync.GuestInLockstep && !GravshipSync.RefuseWhileFlying();
}

[HarmonyPatch(typeof(CompPilotConsole), "StartChoosingDestination_NewTemp")]
static class GravshipHostDestinationPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(out bool __state) {
  __state = false;
  if (GravshipSync.GuestInLockstep || GravshipSync.RefuseWhileFlying()) return false;
  // Vanilla can bypass the picker and start takeoff directly with this local debug flag.
  if (Session.LockstepInputActive && DebugSettings.skipGravshipTileSelection) {
   __state = true;
   DebugSettings.skipGravshipTileSelection = false;
  }
  return true;
 }

 static void Finalizer(bool __state) {
  if (__state) DebugSettings.skipGravshipTileSelection = true;
 }
}

[HarmonyPatch(typeof(SettlementProximityGoodwillUtility), nameof(SettlementProximityGoodwillUtility.CheckConfirmSettle))]
static class GravshipLaunchConfirmationPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix(PlanetTile tile, ref Action settleAction, Building_GravEngine gravEngine) {
  if (gravEngine != null && Session.LockstepInputActive && !Session.InSimulation)
   settleAction = () => GravshipSync.CaptureLaunch(gravEngine, tile);
 }
}

[HarmonyPatch(typeof(GravshipLandingMarker), nameof(GravshipLandingMarker.BeginLanding))]
static class GravshipLandPatch {
 static bool Prefix(GravshipLandingMarker __instance) => !GravshipSync.FromPlayer || !GravshipSync.CaptureLand(__instance);
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), "AbortLanding")]
static class GravshipAbortPatch {
 static bool Prefix() {
  if (!GravshipSync.FromPlayer) return true;
  if (!GravshipSync.GuestRefused()) GravshipSync.SubmitAbort();
  return false;
 }
}

/// <summary>
/// Landing the gravship in co-op: the host alone chooses the spot. On a guest's screen the landing panel
/// (move, land, abort) takes no clicks, a banner says the host is choosing, and the ship's outline is drawn
/// where the host's cursor is while the host moves it, the same way the game draws it for the host.
/// </summary>
internal static class GravshipProjection {
 static IntVec3? projected;
 static GravshipLandingMarker? viewedMarker;
 static Designator_MoveGravship? previewDesignator;
 static readonly List<IntVec3> placedCells = new List<IntVec3>();
 static readonly List<IntVec3> placedThrusterCells = new List<IntVec3>();
 // Where the landing spot first appeared: drawn apart from the moving outline, fixed (it does not turn with the ship).
 static readonly List<IntVec3> originCells = new List<IntVec3>();
 static bool originTaken;

 /// <summary>UI.MouseCell inside Designator_MoveGravship.SelectedUpdate: the host's cursor while it is drawn for a guest.</summary>
 internal static IntVec3 MouseCell() => projected ?? UI.MouseCell();

 static CursorInfo? HostPlacing(Map map) =>
  Session.OtherCursors.FirstOrDefault(c => c.Color == 0 && c.PlacingGravship && !c.World && c.Map == map.uniqueID);

 internal static bool GuestWatching => !Session.Hosting && Session.LockstepInputActive && Find.GravshipController != null && Find.GravshipController.LandingAreaConfirmationInProgress;

 internal static void FollowArrival() {
  var marker = GuestWatching ? GravshipSync.Marker : null;
  if (marker == viewedMarker) return;
  viewedMarker = marker;
  previewDesignator = null;
  originCells.Clear();
  originTaken = false;
  if (marker == null || GravshipSync.LandingMap is not Map map) return;
  if (Find.CurrentMap != map || WorldRendererUtility.WorldSelected)
   CameraJumper.TryJump(marker.Spawned ? marker.Position : map.Center, map, CameraJumper.MovementMode.Cut);
 }

 /// <summary>Every frame on a guest: the outline at the host's cursor.</summary>
 internal static void Update() {
  if (!GuestWatching) return;
  var map = Find.CurrentMap;
  var marker = GravshipSync.Marker;
  if (map == null || marker == null || GravshipSync.LandingMap != map || !WorldRendererUtility.DrawingMap) return;
  if (marker.Spawned) {
   if (!originTaken) {
    originTaken = true;
    foreach (var c in marker.GravshipCells) originCells.Add(c + marker.Position);
   }
   DrawOrigin();
   DrawPlaced(marker);
  }
  var host = HostPlacing(map);
  if (host == null) return;
  var cell = new IntVec3((int)Math.Floor(host.X), 0, (int)Math.Floor(host.Z));
  if (!cell.InBounds(map)) return;
  if (previewDesignator == null || previewDesignator.marker != marker || previewDesignator.map != map)
   previewDesignator = new Designator_MoveGravship(map, marker);
  projected = cell;
  try { previewDesignator.SelectedUpdate(); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not draw the host's gravship outline: " + e.Message, 0x47524156); }
  finally { projected = null; }
 }

 static void DrawOrigin() {
  if (originCells.Count == 0) return;
  GenDraw.DrawFieldEdges(originCells, new Color(0.55f, 0.75f, 1f, 0.9f));
 }

 // Draw the committed footprint from the shared marker on every guest frame.
 // The moving outline is extra and depends on the latest host cursor packet.
 static void DrawPlaced(GravshipLandingMarker marker) {
  var root = marker.Position;
  placedCells.Clear();
  placedThrusterCells.Clear();
  foreach (var cell in marker.GravshipCells) placedCells.Add(cell + root);
  foreach (var cell in marker.ThrusterCells) placedThrusterCells.Add(cell + root);
  GenDraw.DrawFieldEdges(placedCells);
  GenDraw.DrawDiagonalStripes(placedCells, new Color(1f, 1f, 1f, 0.5f));
  GenDraw.DrawFieldEdges(placedThrusterCells, ColorLibrary.Orange);
  foreach (var (thing, data) in marker.gravship.ExteriorDoorPlacements)
   GhostUtility.GhostGraphicFor(thing.Graphic, thing.def, Color.white).DrawFromDef(
    GenThing.TrueCenter(root + data.local, data.rotation, thing.def.Size, AltitudeLayer.MetaOverlays.AltitudeFor()),
    data.rotation, thing.def);
 }

 internal static string Banner() {
  string host = Session.Players.FirstOrDefault(p => p.Host)?.Name ?? CoopUi.T("RoleHost");
  return CoopUi.T("GravHostChoosing", host);
 }
}

[HarmonyPatch(typeof(Designator_MoveGravship), nameof(Designator_MoveGravship.SelectedUpdate))]
static class GravshipProjectionCellPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> code) {
  var mouse = AccessTools.Method(typeof(UI), nameof(UI.MouseCell));
  var replacement = AccessTools.Method(typeof(GravshipProjection), nameof(GravshipProjection.MouseCell));
  foreach (var i in code) { if (i.Calls(mouse)) i.operand = replacement; yield return i; }
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentUpdate))]
static class GravshipControllerUpdatePatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() => !GravshipCutscene.LocalFailed;
 static void Postfix() => GravshipProjection.FollowArrival();
 static void Finalizer(Exception? __exception) {
  if (__exception != null) GravshipCutscene.Fail(__exception);
 }
}

[HarmonyPatch(typeof(GravshipLandingMarker), "DrawAt")]
static class GravshipGuestMarkerDrawPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(GravshipLandingMarker __instance) => !GravshipProjection.GuestWatching || GravshipSync.Marker != __instance;
}

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class GravshipProjectionDrawPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Postfix() { if (GravshipProjection.GuestWatching) GravshipProjection.Update(); }
}

/// <summary>
/// Guests have no landing panel at all (move, land, abort belong to the host): only a banner naming who chooses,
/// while they watch the host's outline. The banner also says when the game waits for others' cutscene.
/// </summary>
[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
static class GravshipGuestPanelPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() => !GravshipProjection.GuestWatching;
 static void Finalizer(WorldComponent_GravshipController __instance) {
  GravshipSync.RestoreQueuedMarker(__instance);
  if (Event.current?.type != EventType.Repaint || Find.ScreenshotModeHandler.Active) return;
  string text;
  if (GravshipCutscene.LocalFailed) text = CoopUi.T("GravCutsceneFailed");
  else if (GravshipCutscene.WaitingForOthers) text = CoopUi.T("GravWaitingCutscene");
  else if (GravshipProjection.GuestWatching) text = GravshipProjection.Banner();
  else return;
  Text.Font = GameFont.Small;
  float w = Math.Min(UI.screenWidth - 40f, Text.CalcSize(text).x + 40f);
  var r = new Rect((UI.screenWidth - w) / 2f, 70f, w, 34f);
  Widgets.DrawBoxSolid(r, new Color(0.08f, 0.08f, 0.08f, 0.9f));
  GUI.color = CoopUi.Warn; Widgets.DrawBox(r);
  Text.Anchor = TextAnchor.MiddleCenter; Widgets.Label(r, text); Text.Anchor = TextAnchor.UpperLeft;
  GUI.color = Color.white;
 }
}

/// <summary>A guest cannot pick the gravship placement tool (only the host places the ship).</summary>
[HarmonyPatch(typeof(DesignatorManager), nameof(DesignatorManager.Select))]
static class GravshipGuestDesignatorPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(Designator des) {
  if (!(des is Designator_MoveGravship) || Session.Hosting || !Session.LockstepInputActive) return true;
  // The game itself selects the tool when the ship reaches an existing map (inside the shared tick): no message then.
  if (Session.InSimulation) return false;
  return !GravshipSync.GuestRefused();
 }
}

/// <summary>Holds the shared clock while the frame-driven takeoff or landing changes the world.</summary>
internal static class GravshipCutscene {
 const double TimeoutSeconds = 90;
 static int startTick = -1;
 static bool localDone, localFailed, peerFailed;
 static double startedAt;
 static readonly HashSet<Peer> required = new HashSet<Peer>();
 static Game? game;

 internal static void Reset() {
  game = Current.Game;
  startTick = -1;
  localDone = localFailed = peerFailed = false;
  required.Clear();
 }

 internal static bool Running {
  get {
   if (!ReferenceEquals(game, Current.Game)) Reset();
   // A healthy guest clears the barrier when the host resumes. A failed guest waits for the checkpoint.
   if (startTick >= 0 && localDone && !localFailed && !Session.Hosting && Find.TickManager.TicksGame != startTick) Reset();
   return startTick >= 0;
  }
 }

 internal static bool LocalFailed => Running && localFailed;
 internal static bool WaitingForOthers => Running && localDone && !localFailed;
 internal static bool HoldsClock => Session.Hosting && Running;
 internal static bool BlocksGuestSteps => !Session.Hosting && Running && (!localDone || localFailed);

 internal static void Start(string what) {
  if (!Session.InSimulation || !Session.LockstepActive) return;
  Reset();
  startTick = Find.TickManager.TicksGame;
  startedAt = Time.realtimeSinceStartup;
  if (Session.Hosting) required.UnionWith(Session.GravshipParticipants());
  try { if (WorldRendererUtility.WorldSelected) CameraJumper.TryHideWorld(); } catch { }
  CoopLog.Write("MOD", "Gravship " + what + " started at tick " + startTick + (Session.Hosting ? "; waiting for " + required.Count + " guests." : "."));
 }

 internal static int Seed(int step) => Gen.HashCombineInt(startTick, 0x47524156 + step);

 internal static void LocalFinished() {
  if (!Running || localDone || localFailed) return;
  localDone = true;
  CoopLog.Write("MOD", "Gravship cutscene finished here after " + (Time.realtimeSinceStartup - startedAt).ToString("F1") + " s.");
  if (!Session.Hosting) Session.SendGravshipReceipt(startTick, failed: false);
 }

 internal static void Fail(Exception error) {
  if (!Running || localFailed) return;
  localFailed = true;
  Log.Error("[RimCoop] Gravship transition failed at tick " + startTick + ": " + error);
  if (!Session.Hosting) Session.SendGravshipReceipt(startTick, failed: true);
 }

 // This is a receipt from an established peer, independent of its view and command queue.
 internal static void ApplyReceipt(Peer peer, int tick, bool failed) {
  if (!Session.Hosting || !Running || tick != startTick || !required.Remove(peer)) return;
  peerFailed |= failed;
  CoopLog.Write("MOD", "Gravship transition " + (failed ? "failed for " : "finished for ") + Session.NameOf(peer) + ".");
 }

 internal static bool AdvanceHost(out bool recoverGuests) {
  recoverGuests = false;
  if (!HoldsClock) return false;
  required.RemoveWhere(peer => !peer.Connected);
  bool timedOut = Time.realtimeSinceStartup - startedAt > TimeoutSeconds;
  if (timedOut && !localDone && !localFailed)
   Fail(new TimeoutException("The host did not finish its gravship transition within " + TimeoutSeconds + " seconds."));
  // A partial host colony cannot be used to recover guests or saved over a healthy colony.
  if (localFailed || !localDone || (!timedOut && required.Count > 0)) return false;
  recoverGuests = peerFailed || required.Count > 0;
  if (required.Count > 0) CoopLog.Write("WARN", "Gravship cutscene timed out for " + required.Count + " guests; loading a fresh checkpoint.");
  Reset();
  return true;
 }

 internal static bool StartsTransition(Intent c) => c.Action == ActionKind.Dialog &&
  ((DialogSync.Op)c.Value == DialogSync.Op.GravLaunch || (DialogSync.Op)c.Value == DialogSync.Op.GravLand);

 internal static bool AllowedWhileHeld(Intent c) {
  if (c.Action != ActionKind.Dialog) return false;
  var op = (DialogSync.Op)c.Value;
  return op == DialogSync.Op.Presence || op == DialogSync.Op.Chat || op == DialogSync.Op.Ping;
 }

 static int depth;
 static TimeSpeed speedBefore;
 /// <summary>A world-changing step of the cutscene: shared simulation, fixed seed (see <see cref="Session.EnterOutsideTick"/>).</summary>
 internal static bool Enter(int step) {
  if (!Running) return false;
  if (depth++ == 0) speedBefore = Find.TickManager.CurTimeSpeed;
  Session.EnterOutsideTick(Seed(step));
  return true;
 }
 internal static void Exit() {
  Session.ExitOutsideTick();
  // TakeoffEnded and LandingEnded set the speed to Normal; a guest's speed follows the host's clock.
  if (--depth == 0 && !Session.Hosting) Find.TickManager.CurTimeSpeed = speedBefore;
 }
}

/// <summary>Keep RimWorld's event ordering and seed the world-changing action on the held tick.</summary>
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class GravshipCutsceneEventPatch {
 static Action SeededByAbort(Action run) {
  int seed = Gen.HashCombineInt(Find.TickManager.TicksGame, 0x41425254 + GravshipSync.AbortSeq++);
  var game = Current.Game;
  return () => {
   if (!ReferenceEquals(game, Current.Game)) return;
   bool previous = GravshipSync.Aborting;
   // Events queued from inside this one are seeded the same way, in the same order on every peer.
   GravshipSync.Aborting = true;
   Session.EnterOutsideTick(seed);
   CoopLog.Write("MOD", "DIAG wrapper seed=" + seed + " tick=" + Find.TickManager.TicksGame + " peek=" + Rand.Int + " maps=" + Find.Maps.Count);
   try { run(); }
   finally { Session.ExitOutsideTick(); GravshipSync.Aborting = previous; }
  };
 }

 internal static bool IsTransitionEvent(string key) => key == "GeneratingGravship" || key == "PreparingForLanding";

 static bool Prefix(ref Action action, string textKey, ref bool doAsynchronously, ref Action? callback) {
  if (action != null && GravshipSync.Aborting && !GravshipCutscene.Running) {
   // Aborting a landing generates a replacement map. Without a shared seed host and guest build different maps.
   doAsynchronously = false;
   action = SeededByAbort(action);
   if (callback != null) callback = SeededByAbort(callback);
   return true;
  }
  if (action == null || !IsTransitionEvent(textKey) || !GravshipCutscene.Running) return true;
  if (GravshipCutscene.LocalFailed) return false;
  var game = Current.Game;
  var run = action;
  var after = callback;
  doAsynchronously = false;
  action = () => {
   if (!ReferenceEquals(game, Current.Game) || GravshipCutscene.LocalFailed || !GravshipCutscene.Enter(1)) return;
   try { run(); }
   catch (Exception e) { GravshipCutscene.Fail(e); }
   finally { GravshipCutscene.Exit(); }
  };
  if (after != null) callback = () => {
   if (!ReferenceEquals(game, Current.Game) || !GravshipCutscene.Running || GravshipCutscene.LocalFailed) return;
   // The terrain capture clears its old render state after it queues this event.
   // Starting the ship capture inside that first capture's callback would clear the new state too.
   try { after(); }
   catch (Exception e) { GravshipCutscene.Fail(e); }
  };
  return true;
 }
}

// A background client can keep updating the shared session without painting the native long-event window.
[HarmonyPatch]
static class GravshipLongEventDisplayPatch {
 static MethodBase? TargetMethod() => AccessTools.PropertyGetter(AccessTools.Inner(typeof(LongEventHandler), "QueuedLongEvent"), "ShouldWaitUntilDisplayed");
 static bool Prepare() => TargetMethod() != null;
 static void Postfix(string ___eventTextKey, ref bool __result) {
  if (__result && ((GravshipCutscene.Running && GravshipCutsceneEventPatch.IsTransitionEvent(___eventTextKey))
      || (Session.Hosting && ___eventTextKey == "RimCoopNativeGameCheckpoint")))
   __result = false;
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), "TakeoffEnded")]
static class GravshipCutsceneTakeoffEndPatch {
 static bool Prepare() => ModsConfig.OdysseyActive && AccessTools.Method(typeof(WorldComponent_GravshipController), "TakeoffEnded") != null;
 static bool Prefix(out bool __state) {
  __state = false;
  if (GravshipCutscene.LocalFailed) return false;
  __state = GravshipCutscene.Enter(2);
  return true;
 }
 static void Finalizer(bool __state, Exception? __exception) {
  if (!__state) return;
  GravshipCutscene.Exit();
  if (__exception == null) GravshipCutscene.LocalFinished();
  else GravshipCutscene.Fail(__exception);
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), "LandingEnded")]
static class GravshipCutsceneLandingEndPatch {
 static bool Prepare() => ModsConfig.OdysseyActive && AccessTools.Method(typeof(WorldComponent_GravshipController), "LandingEnded") != null;
 static bool Prefix(out bool __state) {
  __state = false;
  if (GravshipCutscene.LocalFailed) return false;
  __state = GravshipCutscene.Enter(2);
  return true;
 }
 static void Finalizer(bool __state, Exception? __exception) {
  if (!__state) return;
  GravshipCutscene.Exit();
  if (__exception == null) GravshipCutscene.LocalFinished();
  else GravshipCutscene.Fail(__exception);
 }
}

/// <summary>No save in the middle of a co-op gravship cutscene: the save would hold a half-done takeoff or landing.</summary>
[HarmonyPatch(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame), new[] { typeof(string) })]
static class GravshipCutsceneSavePatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() {
  if (!Session.InCoopSession || !GravshipCutscene.Running) return true;
  Messages.Message(CoopUi.T("GravSaveAfterCutscene"), MessageTypeDefOf.RejectInput, false);
  return false;
 }
}

/// <summary>
/// Odyssey's "pursuing mechanoids" scenario part keeps a timer per map and never forgets a map when the game ends.
/// In the lobby the host saves the scenario to show it to a joining player, and the part still held the
/// previous game's maps, whose info is gone: Map.Parent threw while saving and the guest's copy of the setup
/// pages could not be read. Maps that no longer exist are dropped before the part saves.
/// </summary>
[HarmonyPatch(typeof(ScenPart_PursuingMechanoids), nameof(ScenPart_PursuingMechanoids.ExposeData))]
static class PursuingMechanoidsStaleMapsPatch {
 static readonly AccessTools.FieldRef<ScenPart_PursuingMechanoids, Dictionary<Map, int>>? warning = Field("mapWarningTimers");
 static readonly AccessTools.FieldRef<ScenPart_PursuingMechanoids, Dictionary<Map, int>>? raid = Field("mapRaidTimers");
 static AccessTools.FieldRef<ScenPart_PursuingMechanoids, Dictionary<Map, int>>? Field(string name) =>
  AccessTools.Field(typeof(ScenPart_PursuingMechanoids), name) == null ? null : AccessTools.FieldRefAccess<ScenPart_PursuingMechanoids, Dictionary<Map, int>>(name);
 static bool Prepare() => ModsConfig.OdysseyActive && warning != null && raid != null;
 static void Prefix(ScenPart_PursuingMechanoids __instance) {
  if (Scribe.mode != LoadSaveMode.Saving) return;
  Prune(warning!(__instance));
  Prune(raid!(__instance));
 }
 static void Prune(Dictionary<Map, int>? timers) {
  if (timers == null) return;
  var maps = Current.Game?.Maps;
  foreach (var map in timers.Keys.ToList()) if (map == null || map.info == null || maps == null || !maps.Contains(map)) timers.Remove(map);
 }
}
}
