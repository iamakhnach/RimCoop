using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;

namespace RimCoop {
/// <summary>
/// Save Our Ship 2, orders that changed the game on one computer only.
///  - "Force attack" of ship turrets: the cursor stays with the player, each turret's target is sent to everyone.
///  - "Target shuttles" (also opened by the strafe and bomb buttons of a shuttle): the picked cell is sent to everyone.
///  - The windows that rename a ship or its AI.
///  - Cancelling the landing cursor of boarding shuttles sends them back for everyone.
///  - The buttons that select a weapon group change the selection of the player who pressed them, not everyone's.
///  - A torn off ship part drifts by the shared clock, not by the speed the computer happens to show.
/// </summary>
internal static class SaveOurShipOrders {
 static Type? T(string name) => AccessTools.TypeByName("SaveOurShip2." + name);
 static MethodInfo? Own(string type, string name) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name) : null;

 internal static MethodInfo? TurretTarget => Own("Building_ShipTurret", "SetTarget");
 internal static MethodInfo? NameShip => Own("Dialog_NameShip", "SetName");
 internal static MethodInfo? NameAi => Own("Dialog_NameAI", "SetName");
 internal static MethodInfo? CancelBoardingPrefix => Own("ReturnBoardingParty", "Prefix");
 internal static MethodInfo? ShuttleTargetGizmo => Own("Building_ShipBridge", "GetTargetShuttlesCommand");
 internal static MethodInfo? DetachedTick => Own("DetachedShipPart", "Tick");

 internal static void Register() {
  if (T("Command_TargetShipCombat") is Type aim && TurretTarget is MethodInfo setTarget) {
   GizmoInput.LocalOnly.Add(aim);
   MpApi.MpBridge.SyncMethod(setTarget);
  } else Log.Warning("[RimCoop] Save Our Ship 2 has changed: the aim of ship turrets is not synchronized.");
  foreach (var name in new[] { nameof(RenameShip), nameof(RenameAi), nameof(SetShuttleTarget), nameof(CancelBoarding) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipOrders), name));
  GizmoInput.LocalActions.Add(AccessTools.Method(typeof(ShuttleAim), nameof(ShuttleAim.Run)));
  var groups = GroupSelectButtons().ToList();
  foreach (var button in groups) GizmoInput.LocalActions.Add(button);
  if (groups.Count == 0 || NameShip == null || NameAi == null || CancelBoardingPrefix == null || ShuttleTargetGizmo == null || DetachedTick == null)
   Log.Warning("[RimCoop] Save Our Ship 2 has changed: some of its orders are not synchronized.");
 }

 /// <summary>The lambdas of the turret's "select weapon group" buttons.</summary>
 static IEnumerable<MethodBase> GroupSelectButtons() {
  if (T("Building_ShipTurret") is not Type turret) yield break;
  foreach (var type in new[] { turret }.Concat(turret.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic)))
   foreach (var method in AccessTools.GetDeclaredMethods(type))
    // Lambdas only: their names carry the compiler's brackets.
    if (method.Name.Contains("<") && IlCalls.Of(method).Any(c => c.Name == "Select" && c.DeclaringType?.Name == "WeaponGroupManager"))
     yield return method;
 }

 internal static object? Get(object source, string name) =>
  AccessTools.Field(source.GetType(), name) is FieldInfo field ? field.GetValue(source) : AccessTools.Property(source.GetType(), name)?.GetValue(source);
 static void Set(object target, string name, object? value) {
  if (AccessTools.Field(target.GetType(), name) is FieldInfo field) field.SetValue(target, value);
  else AccessTools.Property(target.GetType(), name)?.SetValue(target, value);
 }

 static object? ShipMap(Map? map) => map?.components.FirstOrDefault(c => c.GetType().Name == "ShipMapComp");

 // ---- names ----

 internal static void RenameShip(Thing bridge, string name) {
  if (bridge != null && !string.IsNullOrEmpty(name) && Get(bridge, "Ship") is object ship) Set(ship, "Name", name);
 }

 internal static void RenameAi(Thing core, string name) {
  if (string.IsNullOrEmpty(name)) return;
  var ai = (core as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompBuildingConsciousness");
  if (ai == null) return;
  Set(ai, "AIName", name);
  if (Get(ai, "Consciousness") is Pawn mind) mind.Name = new NameTriple("", name, "");
 }

 // ---- the target of attack shuttles ----

 internal sealed class ShuttleAim {
  public Thing Bridge = null!;

  public void Run() {
   var bridge = Bridge;
   var ship = ShipMap(bridge.Map);
   if (ship == null || Get(ship, "ShipCombatTargetMap") is not Map enemy) return;
   var own = Get(ship, "ShipCombatOriginMap") as Map;
   SoundDefOf.Tick_Tiny.PlayOneShotOnCamera();
   CameraJumper.TryJump(enemy.Center, enemy);
   var parameters = new TargetingParameters { canTargetPawns = true, canTargetBuildings = true, canTargetLocations = true };
   // A strafe button opens this cursor in the middle of its own press: the general synchronization would take the
   // picked cell for that button's target.
   var pressed = GizmoInput.Local;
   GizmoInput.Local = null;
   try {
    Find.Targeter.BeginTargeting(parameters, target => SetShuttleTarget(bridge, target.Cell), null,
     () => { if (own != null) CameraJumper.TryJump(bridge.Position, own); }, null, true);
   } finally { GizmoInput.Local = pressed; }
  }
 }

 internal static void SetShuttleTarget(Thing bridge, IntVec3 cell) {
  if (bridge != null && ShipMap(bridge.Map) is object ship && Get(ship, "TargetMapComp") is object enemy) Set(enemy, "ShuttleTarget", cell);
 }

 // ---- cancelling a boarding ----

 internal static void CancelBoarding(int shuttle) {
  var find = Own("ShipInteriorMod2", "FindPlayerShipMap");
  // Between two maps the shuttle is nowhere a command could look it up: the mod's own note of it, the same on every
  // computer, has it.
  var data = AccessTools.Field(CancelBoardingPrefix?.DeclaringType, "missionData")?.GetValue(null);
  if (data == null || Get(data, "shuttle") is not Thing vehicle || vehicle.thingIDNumber != shuttle || vehicle.Spawned || find == null) return;
  var ship = ShipMap(find.Invoke(null, null) as Map);
  if (ship == null || Get(ship, "ShuttleMissions") is not IEnumerable missions) return;
  // Two players may confirm at once.
  if (missions.Cast<object>().Any(m => ReferenceEquals(Get(m, "shuttle"), vehicle))) return;
  var register = AccessTools.Method(ship.GetType(), "RegisterShuttleMission");
  var back = Enum.Parse(register.GetParameters()[1].ParameterType, "RETURN");
  var mission = register.Invoke(ship, new[] { vehicle, back });
  Set(mission, "rangeTraveled", Get(ship, "Range"));
  Set(mission, "liftedOffYet", true);
  VehicleTargeting.CancelLanding(vehicle.thingIDNumber);
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipNamePatch {
 static bool Prepare() => SaveOurShipOrders.NameShip != null;
 static MethodBase TargetMethod() => SaveOurShipOrders.NameShip!;
 static bool Prefix(object __instance, string __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  var ship = SaveOurShipOrders.Get(__instance, "ship");
  if (ship == null || (SaveOurShipOrders.Get(ship, "Bridges") as IEnumerable)?.Cast<Thing>().FirstOrDefault() is not Thing bridge) return true;
  SaveOurShipOrders.RenameShip(bridge, __0);
  return false;
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipAiNamePatch {
 static bool Prepare() => SaveOurShipOrders.NameAi != null;
 static MethodBase TargetMethod() => SaveOurShipOrders.NameAi!;
 static bool Prefix(object __instance, string __0) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (SaveOurShipOrders.Get(__instance, "AI") is not ThingComp ai) return true;
  SaveOurShipOrders.RenameAi(ai.parent, __0);
  return false;
 }
}

/// <summary>The mod's own right click on the landing cursor of boarding shuttles.</summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipCancelBoardingPatch {
 static bool Prepare() => SaveOurShipOrders.CancelBoardingPrefix != null;
 static MethodBase TargetMethod() => SaveOurShipOrders.CancelBoardingPrefix!;
 static bool Prefix(object __0, ref bool __result) {
  if (!MpApi.MpBridge.Capturing) return true;
  var data = AccessTools.Field(SaveOurShipOrders.CancelBoardingPrefix!.DeclaringType!, "missionData")?.GetValue(null);
  if (data == null) return true;
  var current = Event.current;
  if (!(current.type == EventType.MouseDown && current.button == 1 || KeyBindingDefOf.Cancel.KeyDownEvent)) return true;
  if (SaveOurShipOrders.Get(data, "shuttle") is not Thing shuttle) return true;
  // The mod never forgets its last boarding shuttle: another vehicle's cursor closes as usual.
  if (!ReferenceEquals(SaveOurShipOrders.Get(__0, "vehicle"), shuttle)) { __result = true; return false; }
  if (SaveOurShipOrders.Get(data, "mission")?.ToString() != "BOARD") return true;
  current.Use();
  Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("SoS.CancelBoarding".Translate(), () => SaveOurShipOrders.CancelBoarding(shuttle.thingIDNumber)));
  __result = false;
  return false;
 }
}

/// <summary>The "target shuttles" button runs our cursor, which sends the cell.</summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipShuttleTargetPatch {
 static bool Prepare() => SaveOurShipOrders.ShuttleTargetGizmo != null;
 static MethodBase TargetMethod() => SaveOurShipOrders.ShuttleTargetGizmo!;
 static void Postfix(Thing __instance, Command_Action __result) {
  if (Session.LockstepControllingClock) __result.action = new SaveOurShipOrders.ShuttleAim { Bridge = __instance }.Run;
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipDriftPatch {
 static bool Prepare() => SaveOurShipOrders.DetachedTick != null;
 static MethodBase TargetMethod() => SaveOurShipOrders.DetachedTick!;
 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var shown = AccessTools.PropertyGetter(typeof(TickManager), nameof(TickManager.CurTimeSpeed));
  foreach (var i in instructions) {
   if (i.Calls(shown)) { i.opcode = OpCodes.Call; i.operand = AccessTools.Method(typeof(SaveOurShipDriftPatch), nameof(Speed)); }
   yield return i;
  }
 }
 static TimeSpeed Speed(TickManager ticks) => Session.LockstepControllingClock ? TimeSpeed.Normal : ticks.CurTimeSpeed;
}
}
