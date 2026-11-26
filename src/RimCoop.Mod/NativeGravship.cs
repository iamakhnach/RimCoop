using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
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
  GravshipSync.SubmitAbort();
  return false;
 }
}
}
