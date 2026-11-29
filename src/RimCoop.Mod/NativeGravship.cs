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

namespace RimCoop {
/// <summary>
/// The gravship (Odyssey) in co-op. The launch ritual is a ritual command (RitualSync, with the window's
/// three boarding options). When the ritual ends, every peer's game opens the destination picker; the
/// first player to pick a tile sends it, and every peer takes off to that tile at the same tick (the
/// other players' pickers close). On arrival the landing spot is placed, rotated, confirmed or aborted
/// by commands, so every copy lands the same ship at the same place.
/// </summary>
internal static class GravshipSync {
 internal static bool Replaying;

 /// <summary>Only the host places, turns, lands or aborts the landing; guests watch the host's outline.</summary>
 internal static bool GuestRefused() {
  if (Session.Hosting || !Session.LockstepInputActive) return false;
  Messages.Message(CoopUi.T("GravHostPlaces"), MessageTypeDefOf.RejectInput, false);
  return true;
 }

 internal static bool FromPlayer => !Replaying && !Session.InSimulation && Session.LockstepInputActive && NativeInputEvent.IsPlayerInput();

 static readonly FieldInfo? markerField = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker");
 static readonly FieldInfo? moveMarker = AccessTools.Field(typeof(Designator_MoveGravship), "marker");

 static void Submit(DialogSync.Op op, Map? map, string option, int x = 0, int z = 0, int value2 = 0) {
  string mapId = (map ?? Find.CurrentMap ?? Find.AnyPlayerHomeMap)?.uniqueID.ToString() ?? "";
  Session.SubmitLockstep(ActionKind.Dialog, value2, x, z, value: (int)op, mapId: mapId, option: option);
 }

 // ---- launch: the destination tile ----

 /// <summary>The picker's "go" closure (it holds the tile and the console): found by what it calls.</summary>
 internal static MethodInfo? LaunchClosure() {
  foreach (var nested in typeof(CompPilotConsole).GetNestedTypes(BindingFlags.NonPublic | BindingFlags.Public)) {
   if (AccessTools.Field(nested, "tile")?.FieldType != typeof(PlanetTile)) continue;
   foreach (var m in nested.GetMethods(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.DeclaredOnly))
    if (m.GetParameters().Length == 0 && IlCalls.Of(m).Any(c => c.Name == nameof(WorldComponent_GravshipController.InitiateTakeoff))) return m;
  }
  return null;
 }

 static FieldInfo? OuterField(Type closure) => closure.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic).FirstOrDefault(f => f.FieldType.DeclaringType == typeof(CompPilotConsole) && f.FieldType != closure);

 internal static bool CaptureLaunch(object closure) {
  var type = closure.GetType();
  var outerField = OuterField(type);
  var outer = outerField?.GetValue(closure);
  var tile = (PlanetTile)AccessTools.Field(type, "tile").GetValue(closure);
  var console = outer == null ? null : AccessTools.Field(outer.GetType(), "<>4__this")?.GetValue(outer) as CompPilotConsole;
  bool launching = outer != null && AccessTools.Field(outer.GetType(), "launching")?.GetValue(outer) is bool b && b;
  if (console?.parent == null || console.parent.thingIDNumber <= 0 || !tile.Valid) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  Submit(DialogSync.Op.GravLaunch, console.parent.Map, WorldTargets.Encode(new GlobalTargetInfo(tile)), value2: console.parent.thingIDNumber, x: launching ? 1 : 0);
  return true;
 }

 internal static string? ApplyLaunch(Intent c) {
  var console = EditAddress.FindThing(c.Pawn)?.TryGetComp<CompPilotConsole>();
  if (console?.parent?.Map == null) return "The target no longer exists";
  if (!WorldTargets.TryDecode(c.Option ?? "", out var target) || !target.Tile.Valid) return "The target no longer exists";
  var go = LaunchClosure();
  if (go == null) return "This action is not synchronized in co-op yet";
  var closureType = go.DeclaringType!;
  var outerField = OuterField(closureType);
  if (outerField == null) return "This action is not synchronized in co-op yet";
  var outer = Activator.CreateInstance(outerField.FieldType, true);
  AccessTools.Field(outer.GetType(), "<>4__this")?.SetValue(outer, console);
  AccessTools.Field(outer.GetType(), "launching")?.SetValue(outer, c.X == 1);
  AccessTools.Field(outer.GetType(), "curTile")?.SetValue(outer, console.parent.Map.Tile);
  AccessTools.Field(outer.GetType(), "curLayer")?.SetValue(outer, console.parent.Map.Tile.Layer);
  var closure = Activator.CreateInstance(closureType, true);
  AccessTools.Field(closureType, "tile").SetValue(closure, target.Tile);
  outerField.SetValue(closure, outer);
  Replaying = true;
  try { go.Invoke(closure, null); }
  catch (TargetInvocationException e) { Log.Warning("[RimCoop] Gravship launch failed: " + e.InnerException); return "The gravship could not take off"; }
  finally { Replaying = false; }
  // Every player's picker opened when the ritual ended; one choice ends them all.
  try { if (Find.TilePicker != null && Find.TilePicker.Active) AccessTools.Method(typeof(TilePicker), "StopTargeting")?.Invoke(Find.TilePicker, null); } catch { }
  return null;
 }

 // ---- landing: place, rotate, confirm, abort ----

 internal static GravshipLandingMarker? Marker => markerField?.GetValue(Find.GravshipController) as GravshipLandingMarker;

 internal static bool CaptureMove(Designator_MoveGravship designator, IntVec3 cell) {
  if (GuestRefused()) return true;
  var marker = moveMarker?.GetValue(designator) as GravshipLandingMarker ?? Marker;
  if (marker == null || marker.thingIDNumber <= 0) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  Submit(DialogSync.Op.GravMove, marker.Map, marker.GravshipRotation.AsInt.ToString(CultureInfo.InvariantCulture), cell.x, cell.z, marker.thingIDNumber);
  return true;
 }

 internal static string? ApplyMove(Intent c) {
  if (!(EditAddress.FindThing(c.Pawn) is GravshipLandingMarker marker)) return "The target no longer exists";
  var controller = Find.GravshipController;
  var designator = controller?.MoveDesignator();
  if (designator == null) return "The target no longer exists";
  if (int.TryParse(c.Option, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rot)) marker.GravshipRotation = new Rot4(rot);
  var cell = new IntVec3(c.X, 0, c.Z);
  var map = marker.MapHeld ?? marker.Map;
  if (map == null || !cell.InBounds(map)) return "Cell is outside the map";
  Replaying = true;
  try { designator.DesignateSingleCell(cell); }
  finally { Replaying = false; }
  return null;
 }

 internal static bool CaptureLand(GravshipLandingMarker marker) {
  if (GuestRefused()) return true;
  if (marker.thingIDNumber <= 0) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  Submit(DialogSync.Op.GravLand, marker.Map, "", value2: marker.thingIDNumber);
  return true;
 }

 internal static string? ApplyLand(Intent c) {
  if (!(EditAddress.FindThing(c.Pawn) is GravshipLandingMarker marker) || !marker.Spawned) return "The target no longer exists";
  var controller = Find.GravshipController;
  Replaying = true;
  try { marker.BeginLanding(controller); markerField?.SetValue(controller, null); }
  finally { Replaying = false; }
  return null;
 }

 internal static string? ApplyAbort(Intent c) {
  var controller = Find.GravshipController;
  if (controller == null || !controller.LandingAreaConfirmationInProgress) return "The landing is no longer waiting";
  Replaying = true;
  try { AccessTools.Method(typeof(WorldComponent_GravshipController), "AbortLanding").Invoke(controller, null); }
  finally { Replaying = false; }
  return null;
 }

 internal static void SubmitAbort() => Submit(DialogSync.Op.GravAbort, Marker?.Map, "");
}

[HarmonyPatch]
static class GravshipLaunchTilePatch {
 static bool Prepare() => ModsConfig.OdysseyActive && GravshipSync.LaunchClosure() != null;
 static MethodBase TargetMethod() => GravshipSync.LaunchClosure()!;
 static bool Prefix(object __instance) => !GravshipSync.FromPlayer || !GravshipSync.CaptureLaunch(__instance);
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

 /// <summary>UI.MouseCell inside Designator_MoveGravship.SelectedUpdate: the host's cursor while it is drawn for a guest.</summary>
 internal static IntVec3 MouseCell() => projected ?? UI.MouseCell();

 static CursorInfo? HostPlacing(Map map) =>
  Session.OtherCursors.FirstOrDefault(c => c.Color == 0 && c.PlacingGravship && !c.World && c.Map == map.uniqueID);

 internal static bool GuestWatching => !Session.Hosting && Session.LockstepInputActive && Find.GravshipController != null && Find.GravshipController.LandingAreaConfirmationInProgress;

 /// <summary>Every frame on a guest: the outline at the host's cursor.</summary>
 internal static void Update() {
  if (!GuestWatching) return;
  var map = Find.CurrentMap;
  var marker = GravshipSync.Marker;
  if (map == null || marker == null || marker.Map != map) return;
  var host = HostPlacing(map);
  if (host == null) return;
  var cell = new IntVec3((int)Math.Floor(host.X), 0, (int)Math.Floor(host.Z));
  if (!cell.InBounds(map)) return;
  var designator = Find.GravshipController.MoveDesignator();
  if (designator == null) return;
  projected = cell;
  try { designator.SelectedUpdate(); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Could not draw the host's gravship outline: " + e.Message, 0x47524156); }
  finally { projected = null; }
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

[HarmonyPatch(typeof(MapInterface), nameof(MapInterface.MapInterfaceUpdate))]
static class GravshipProjectionDrawPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Postfix() { if (GravshipProjection.GuestWatching) GravshipProjection.Update(); }
}

/// <summary>A guest's landing panel: drawn as usual but takes no clicks or keys; a banner names who chooses.</summary>
[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
static class GravshipGuestPanelPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix(out EventType? __state) {
  __state = null;
  var ev = Event.current;
  if (ev == null || !GravshipProjection.GuestWatching) return;
  if (ev.type == EventType.MouseDown || ev.type == EventType.MouseUp || ev.type == EventType.KeyDown || ev.type == EventType.KeyUp) { __state = ev.type; ev.type = EventType.Ignore; }
 }
 static void Finalizer(EventType? __state) {
  if (__state != null && Event.current != null && Event.current.type == EventType.Ignore) Event.current.type = __state.Value;
  if (!GravshipProjection.GuestWatching || Event.current?.type != EventType.Repaint || Find.ScreenshotModeHandler.Active) return;
  string text = GravshipProjection.Banner();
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

/// <summary>
/// Takeoff and landing in co-op. Vanilla runs them from frames, not ticks: a render of the ship, a camera pan,
/// half a second of real time, a long event that lifts the ship off the map (or places it on the new one), a
/// 10-second cutscene, and only then the map is abandoned and the ship starts its flight (or the landing outcome
/// is rolled). Each player's computer got there at a different tick while the shared clock kept running: in one
/// log the host's ship was already flying at tick 9960 while the guest's colony was still on the old map, and a
/// resync in the middle of the cutscene broke both games. In a co-op session the same steps run at once, inside
/// the shared tick where the launch or landing command is applied, so every player's copy changes at the same
/// tick; the cutscene is skipped.
/// </summary>
internal static class GravshipCoopFlight {
 static readonly FieldInfo? mapField = AccessTools.Field(typeof(WorldComponent_GravshipController), "map");
 static readonly FieldInfo? gravshipField = AccessTools.Field(typeof(WorldComponent_GravshipController), "gravship");
 static readonly FieldInfo? takeoffTileField = AccessTools.Field(typeof(WorldComponent_GravshipController), "takeoffTile");
 static readonly FieldInfo? landingTileField = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingTile");
 static readonly FieldInfo? anchorField = AccessTools.Field(typeof(WorldComponent_GravshipController), "mapHasGravAnchor");
 static readonly FieldInfo? markerField = AccessTools.Field(typeof(WorldComponent_GravshipController), "landingMarker");
 static readonly MethodInfo? resetCutscene = AccessTools.Method(typeof(WorldComponent_GravshipController), "ResetCutscene");
 static readonly MethodInfo? placeGravship = AccessTools.Method(typeof(WorldComponent_GravshipController), "PlaceGravship");
 static readonly MethodInfo? landingEnded = AccessTools.Method(typeof(WorldComponent_GravshipController), "LandingEnded");

 /// <summary>The takeoff and landing below need every private member they touch; otherwise vanilla runs (and may desync).</summary>
 internal static bool Ready => mapField != null && gravshipField != null && takeoffTileField != null && landingTileField != null && anchorField != null
  && markerField != null && resetCutscene != null && placeGravship != null && landingEnded != null;

 internal static bool Active => Ready && Session.InSimulation && Session.LockstepActive;

 /// <summary>InitiateTakeoff + the "GeneratingGravship" long event + TakeoffEnded, without the render and the cutscene.</summary>
 internal static void Takeoff(WorldComponent_GravshipController controller, Building_GravEngine engine, PlanetTile targetTile) {
  var map = engine.Map;
  bool anchor = map.listerThings.AnyThingWithDef(ThingDefOf.GravAnchor);
  mapField!.SetValue(controller, map);
  takeoffTileField!.SetValue(controller, map.Tile);
  landingTileField!.SetValue(controller, targetTile);
  anchorField!.SetValue(controller, anchor);
  var gravship = GravshipUtility.GenerateGravship(engine);
  if (gravship == null) { mapField.SetValue(controller, null); CoopLog.Write("WARN", "The gravship could not take off: the engine is not on a map."); return; }
  gravshipField!.SetValue(controller, gravship);
  if (anchor) map.GetComponent<VacuumComponent>()?.RebuildData();
  // TakeoffEnded, minus its camera shake, sound and game speed (speed belongs to the host's clock).
  if (!anchor) GravshipUtility.AbandonMap(map);
  else GravshipUtility.UpdateBillDestinations(map);
  GravshipUtility.TravelTo(gravship, map.Tile, targetTile);
  mapField.SetValue(controller, null);
  resetCutscene!.Invoke(controller, null);
  CoopLog.Write("MOD", "Gravship took off inside the shared clock at tick " + Find.TickManager.TicksGame + " (cutscene skipped in co-op).");
 }

 /// <summary>InitiateLanding + the "PreparingForLanding" long event + LandingEnded, without the renders and the cutscene.</summary>
 internal static void Land(WorldComponent_GravshipController controller, Gravship gravship, Map map, IntVec3 landingPos) {
  mapField!.SetValue(controller, map);
  gravshipField!.SetValue(controller, null);
  if (markerField!.GetValue(controller) is GravshipLandingMarker marker) {
   var bounds = CellRect.FromCellList(marker.GravshipCells).ExpandedBy(15).MovedBy(landingPos.x, landingPos.z);
   foreach (var pawn in map.mapPawns.AllPawnsSpawned.ToList()) if (bounds.Contains(pawn.Position)) pawn.pather?.ResetToCurrentPosition();
   WorldComponent_GravshipController.DestroyTreesAroundSubstructure(map, new HashSet<IntVec3>(marker.GravshipCells.Select(c => c + landingPos)));
  }
  placeGravship!.Invoke(controller, new object[] { gravship, landingPos, map });
  gravshipField.SetValue(controller, gravship);
  var speed = Find.TickManager.CurTimeSpeed;
  try { landingEnded!.Invoke(controller, null); }
  finally { Find.TickManager.CurTimeSpeed = speed; }
  CoopLog.Write("MOD", "Gravship landed inside the shared clock at tick " + Find.TickManager.TicksGame + " (cutscene skipped in co-op).");
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff))]
static class GravshipCoopTakeoffPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(WorldComponent_GravshipController __instance, Building_GravEngine engine, PlanetTile targetTile) {
  if (!GravshipCoopFlight.Active || engine?.Map == null) return true;
  GravshipCoopFlight.Takeoff(__instance, engine, targetTile);
  return false;
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateLanding))]
static class GravshipCoopLandingPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(WorldComponent_GravshipController __instance, Gravship gravship, Map map, IntVec3 landingPos) {
  if (!GravshipCoopFlight.Active || gravship == null || map == null) return true;
  GravshipCoopFlight.Land(__instance, gravship, map, landingPos);
  return false;
 }
}
}
