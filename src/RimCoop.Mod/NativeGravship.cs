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
/// <summary>Odyssey gravship travel in co-op. The host confirms takeoff, picks the
/// destination and places the landing marker. Each peer applies the same shared commands.</summary>
internal static class GravshipSync {
 internal static bool Replaying;

 /// <summary>Only the host places, turns, lands or aborts the landing; guests watch the host's outline.</summary>
 internal static bool GuestRefused() {
  if (Session.Hosting || !Session.LockstepInputActive) return false;
  Messages.Message(CoopUi.T("GravHostPlaces"), MessageTypeDefOf.RejectInput, false);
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
  if (GuestInLockstep) return true;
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
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostLaunches");
  if (GravshipCutscene.Running || WorldComponent_GravshipController.CutsceneInProgress) return "The gravship is already taking off or landing";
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
  // Only the host opened the destination picker. Keep any unrelated guest picker open.
  try { if (Session.Hosting && Find.TilePicker != null && Find.TilePicker.Active) AccessTools.Method(typeof(TilePicker), "StopTargeting")?.Invoke(Find.TilePicker, null); } catch { }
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
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  var controller = Find.GravshipController;
  // On a map that already exists (GravshipUtility.ArriveExistingMap) the marker is not on the map until it is
  // placed the first time, so it is not found among the map's things: it is the controller's own marker.
  var marker = EditAddress.FindThing(c.Pawn) as GravshipLandingMarker;
  if (marker == null && Marker is GravshipLandingMarker own && own.thingIDNumber == c.Pawn) marker = own;
  if (marker == null) return "The target no longer exists";
  var designator = controller?.MoveDesignator();
  if (designator == null) return "The target no longer exists";
  if (int.TryParse(c.Option, NumberStyles.Integer, CultureInfo.InvariantCulture, out int rot)) marker.GravshipRotation = new Rot4(rot);
  var cell = new IntVec3(c.X, 0, c.Z);
  var map = marker.MapHeld ?? controller.landingMap ?? marker.Map;
  if (map == null || !cell.InBounds(map)) return "Cell is outside the map";
  // DesignateSingleCell ends with DesignatorManager.Deselect(): right for the host, who holds the tool, but on a
  // guest it dropped whatever the guest was building at that moment.
  var guestTool = Session.Hosting ? null : Find.DesignatorManager.SelectedDesignator;
  Replaying = true;
  try { designator.DesignateSingleCell(cell); }
  finally { Replaying = false; }
  if (guestTool != null && !(guestTool is Designator_MoveGravship) && Find.DesignatorManager.SelectedDesignator == null) Find.DesignatorManager.Select(guestTool);
  return null;
 }

 internal static bool CaptureLand(GravshipLandingMarker marker) {
  if (GuestRefused()) return true;
  if (marker.thingIDNumber <= 0) { Session.Notify("This action is not synchronized in co-op yet"); return true; }
  Submit(DialogSync.Op.GravLand, marker.Map, "", value2: marker.thingIDNumber);
  return true;
 }

 internal static string? ApplyLand(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  if (GravshipCutscene.Running || WorldComponent_GravshipController.CutsceneInProgress) return "The gravship is already taking off or landing";
  if (!(EditAddress.FindThing(c.Pawn) is GravshipLandingMarker marker) || !marker.Spawned) return "The target no longer exists";
  var controller = Find.GravshipController;
  if (controller == null || markerField == null) return "The target no longer exists";
  // The host's landing button can clear the controller field before the queued command runs.
  // InitiateLanding reads the field to calculate the landing footprint, even with a valid marker argument.
  markerField.SetValue(controller, marker);
  Replaying = true;
  try { marker.BeginLanding(controller); markerField.SetValue(controller, null); }
  finally { Replaying = false; }
  return null;
 }

 internal static string? ApplyAbort(Intent c) {
  if (!Session.IsHostScope(c.Scope)) return CoopUi.T("GravHostPlaces");
  var controller = Find.GravshipController;
  if (controller == null || !controller.LandingAreaConfirmationInProgress) return "The landing is no longer waiting";
  Replaying = true;
  try { AccessTools.Method(typeof(WorldComponent_GravshipController), "AbortLanding").Invoke(controller, null); }
  finally { Replaying = false; }
  return null;
 }

 internal static void SubmitAbort() => Submit(DialogSync.Op.GravAbort, Marker?.Map, "");
}

[HarmonyPatch(typeof(GravshipUtility), "PreLaunchConfirmation")]
static class GravshipHostConfirmationPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() => !GravshipSync.GuestInLockstep;
}

[HarmonyPatch(typeof(CompPilotConsole), "StartChoosingDestination_NewTemp")]
static class GravshipHostDestinationPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix(out bool __state) {
  __state = false;
  if (GravshipSync.GuestInLockstep) return false;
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

/// <summary>
/// Guests have no landing panel at all (move, land, abort belong to the host): only a banner naming who chooses,
/// while they watch the host's outline. The banner also says when the game waits for others' cutscene.
/// </summary>
[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.WorldComponentOnGUI))]
static class GravshipGuestPanelPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static bool Prefix() => !GravshipProjection.GuestWatching;
 static void Finalizer() {
  if (Event.current?.type != EventType.Repaint || Find.ScreenshotModeHandler.Active) return;
  string text;
  if (GravshipCutscene.WaitingForOthers) text = CoopUi.T("GravWaitingCutscene");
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

/// <summary>
/// Takeoff and landing in co-op, with the game's cutscene. Vanilla runs them from frames, not ticks: a render of
/// the ship, a camera pan, half a second of real time, a long event that lifts the ship off the map (or places it
/// on the new one), a 10-second cutscene, and only then the map is abandoned and the ship starts its flight (or
/// the landing outcome is rolled). Each player's computer got there at a different tick while the shared clock
/// kept running: in one log the host's ship was already flying at tick 9960 while the guest's colony was still on
/// the old map.
///
/// Now the takeoff or landing command starts the cutscene on every player's screen at the same tick and the
/// shared clock stops there (the host issues no ticks and keeps other orders queued). The steps that change the
/// world run on each computer when its cutscene reaches them, but on that frozen tick, inside the shared
/// simulation, with the same random seed: so every copy ends up the same. When a player's cutscene has ended,
/// their game tells the others through the shared queue; the clock runs again once every player is done
/// (or after 90 seconds, if someone's game never finishes it).
/// </summary>
internal static class GravshipCutscene {
 const double TimeoutSeconds = 90;
 static int startTick = -1;
 static bool localDone;
 static double startedAt;
 static readonly HashSet<string> done = new HashSet<string>();
 // Host: the guests playing when the cutscene started (a guest who reconnects meanwhile gets a new scope and a fresh colony after it).
 static readonly HashSet<string> required = new HashSet<string>();
 static Game? game;

 static void Check() { if (!ReferenceEquals(game, Current.Game)) { game = Current.Game; startTick = -1; done.Clear(); } }

 /// <summary>A co-op cutscene is under way on this computer (started by a shared command).</summary>
 internal static bool Running {
  get {
   Check();
   // A guest keeps the cutscene's tick after its own cutscene ended, to show why the game is still stopped;
   // it is over once the host's clock moves on.
   if (startTick >= 0 && localDone && !Session.Hosting && Find.TickManager.TicksGame != startTick) startTick = -1;
   return startTick >= 0;
  }
 }

 /// <summary>This player's cutscene ended and the game waits for the others' (banner).</summary>
 internal static bool WaitingForOthers => Running && localDone && (!Session.Hosting || HoldsClock);

 /// <summary>Inside the shared tick that applies the takeoff or landing.</summary>
 internal static void Start(string what) {
  if (!Session.InSimulation || !Session.LockstepActive) return;
  Check();
  startTick = Find.TickManager.TicksGame;
  localDone = false;
  startedAt = Time.realtimeSinceStartup;
  done.Clear();
  required.Clear();
  if (Session.Hosting) foreach (var scope in Session.ConnectedGuestScopes()) required.Add(scope);
  // The cutscene renders this map; a player looking at the planet would not see it (and the render may wait).
  try { if (WorldRendererUtility.WorldSelected) CameraJumper.TryHideWorld(); } catch { }
  CoopLog.Write("MOD", "Gravship " + what + " cutscene started at tick " + startTick + "; the shared clock waits for every player's cutscene.");
 }

 /// <summary>Seed for a world-changing step of the cutscene: the same on every computer.</summary>
 internal static int Seed(int step) => Gen.HashCombineInt(startTick, 0x47524156 + step);

 /// <summary>TakeoffEnded / LandingEnded ran on this computer.</summary>
 internal static void LocalFinished() {
  if (!Running || localDone) return;
  localDone = true;
  CoopLog.Write("MOD", "Gravship cutscene finished here after " + (Time.realtimeSinceStartup - startedAt).ToString("F1") + " s.");
  DialogSync.SubmitGravDone(startTick);
 }

 internal static string? ApplyDone(Intent c) {
  Check();
  if (startTick >= 0 && c.Option == startTick.ToString(CultureInfo.InvariantCulture)) done.Add(c.Scope ?? "");
  return null;
 }

 /// <summary>Host: the shared clock stays at the cutscene's tick.</summary>
 internal static bool HoldsClock {
  get {
   if (!Session.Hosting || !Running) return false;
   var connected = new HashSet<string>(Session.ConnectedGuestScopes());
   bool waiting = !localDone || required.Any(s => connected.Contains(s) && !done.Contains(s));
   if (!waiting) { startTick = -1; return false; }
   if (Time.realtimeSinceStartup - startedAt > TimeoutSeconds) {
    CoopLog.Write("WARN", "A player's gravship cutscene did not finish in " + TimeoutSeconds + " s; the game goes on.");
    startTick = -1;
    return false;
   }
   return true;
  }
 }

 /// <summary>Host: orders that may run while the cutscene holds the clock (they never touch the world).</summary>
 internal static bool AllowedWhileHeld(Intent c) {
  if (c.Action != ActionKind.Dialog) return false;
  var op = (DialogSync.Op)c.Value;
  return op == DialogSync.Op.GravDone || op == DialogSync.Op.Presence || op == DialogSync.Op.Chat || op == DialogSync.Op.Ping;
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

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateTakeoff))]
static class GravshipCutsceneTakeoffPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix() => GravshipCutscene.Start("takeoff");
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), nameof(WorldComponent_GravshipController.InitiateLanding))]
static class GravshipCutsceneLandingPatch {
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix() => GravshipCutscene.Start("landing");
}

/// <summary>The long events of the cutscene (lift the ship off, place it) run at once, as a step of the shared simulation.</summary>
[HarmonyPatch(typeof(LongEventHandler), nameof(LongEventHandler.QueueLongEvent), new[] { typeof(Action), typeof(string), typeof(bool), typeof(Action<Exception>), typeof(bool), typeof(bool), typeof(Action) })]
static class GravshipCutsceneEventPatch {
 static bool Prefix(Action action, string textKey, Action<Exception> exceptionHandler, Action callback) {
  if (action == null || (textKey != "GeneratingGravship" && textKey != "PreparingForLanding") || !GravshipCutscene.Running || Session.InSimulation) return true;
  if (!GravshipCutscene.Enter(1)) return true;
  try { action(); }
  catch (Exception e) { if (exceptionHandler != null) exceptionHandler(e); else Log.Error("[RimCoop] Gravship " + textKey + " failed: " + e); }
  finally { GravshipCutscene.Exit(); }
  try { callback?.Invoke(); } catch (Exception e) { Log.Error("[RimCoop] Gravship " + textKey + " callback failed: " + e); }
  return false;
 }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), "TakeoffEnded")]
static class GravshipCutsceneTakeoffEndPatch {
 static bool Prepare() => ModsConfig.OdysseyActive && AccessTools.Method(typeof(WorldComponent_GravshipController), "TakeoffEnded") != null;
 static void Prefix(out bool __state) => __state = GravshipCutscene.Enter(2);
 static void Finalizer(bool __state) { if (!__state) return; GravshipCutscene.Exit(); GravshipCutscene.LocalFinished(); }
}

[HarmonyPatch(typeof(WorldComponent_GravshipController), "LandingEnded")]
static class GravshipCutsceneLandingEndPatch {
 static bool Prepare() => ModsConfig.OdysseyActive && AccessTools.Method(typeof(WorldComponent_GravshipController), "LandingEnded") != null;
 static void Prefix(out bool __state) => __state = GravshipCutscene.Enter(2);
 static void Finalizer(bool __state) { if (!__state) return; GravshipCutscene.Exit(); GravshipCutscene.LocalFinished(); }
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
