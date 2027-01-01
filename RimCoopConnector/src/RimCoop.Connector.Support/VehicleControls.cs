using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Controls of Vehicle Framework that change the game from inside the drawing of a gizmo or a window, so the general
/// synchronization of buttons never saw them: a turret's gizmo (stop, unload, reload, fire mode, automatic aim), the
/// ammunition a turret loads by itself, the fuel gizmo (refuel from cargo, plug in and out) and the vehicle's name.
/// </summary>
internal static class VehicleControls {
 static Type? T(string name) => AccessTools.TypeByName("Vehicles." + name) ?? AccessTools.TypeByName("Vehicles.Rendering." + name);
 static MethodInfo? M(string type, string name, params Type[] args) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name, args) : null;

 internal static IEnumerable<MethodBase> TurretCalls() => new MethodBase?[] {
  M("VehicleTurret", "TryClearChamber"), M("VehicleTurret", "CycleFireMode"), M("VehicleTurret", "SwitchAutoTarget"),
  M("VehicleTurret", "Reload"), M("VehicleTurret", "Reload", typeof(ThingDef)) }.Where(m => m != null)!;
 internal static MethodInfo? TurretGizmo => M("Command_CooldownAction", "GizmoOnGUI", typeof(UnityEngine.Vector2), typeof(float), typeof(GizmoRenderParms));
 internal static MethodInfo? SetTarget => M("VehicleTurret", "SetTarget", typeof(LocalTargetInfo));
 internal static MethodInfo? AmmoWindow => M("Dialog_ConfigureTurret", "DoWindowContents", typeof(UnityEngine.Rect));
 static Type? Loads => T("VehicleTurret") is Type t ? AccessTools.Field(t, "loadConfig")?.FieldType : null;
 internal static MethodInfo? LoadCount => Loads is Type t ? AccessTools.DeclaredMethod(t, "Set", new[] { typeof(ThingDef), typeof(int) }) : null;
 internal static MethodInfo? LoadEnabled => Loads is Type t ? AccessTools.DeclaredMethod(t, "SetEnabled", new[] { typeof(ThingDef), typeof(bool) }) : null;
 internal static MethodInfo? FuelFromCargo => M("CompFueledTravel", "ConsumeFuelFromInventory", typeof(int));
 internal static MethodInfo? PowerToggle => M("Gizmo_RefuelableFuelTravel", "ToggleCharging");
 internal static MethodInfo? NameWindow => M("Dialog_GiveVehicleName", "DoWindowContents", typeof(UnityEngine.Rect));

 internal static void Register() {
  foreach (var name in new[] { nameof(SendTurret), nameof(SendLoad), nameof(SendPower), nameof(SendName) })
   MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(VehicleControls), name));
  if (FuelFromCargo != null) MpApi.MpBridge.SyncMethod(FuelFromCargo);
  if (TurretCalls().Count() != 5 || TurretGizmo == null || SetTarget == null || AmmoWindow == null || LoadCount == null || LoadEnabled == null
    || FuelFromCargo == null || PowerToggle == null || NameWindow == null) Log.Warning("[RimCoop] Vehicle Framework has changed: some of its controls are not synchronized.");
 }

 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name) is FieldInfo f ? f.GetValue(source) : AccessTools.Property(source.GetType(), name)?.GetValue(source);

 static object? Turret(Thing? vehicle, string key) {
  var comp = vehicle == null ? null : Get(vehicle, "CompVehicleTurrets");
  return comp == null ? null : ((IEnumerable)Get(comp, "turrets")!).Cast<object>().FirstOrDefault(t => (string?)Get(t, "key") == key);
 }

 // ---- the turret's gizmo ----

 /// <summary>Set while a turret's gizmo draws: the only place where this player takes a turret's target away.</summary>
 internal static bool DrawingGizmo;

 internal static bool CaptureTurret(object turret, string call, ThingDef? ammo) {
  if (!MpApi.MpBridge.Capturing || Get(turret, "vehicle") is not Thing vehicle) return true;
  SendTurret(vehicle, (string)Get(turret, "key")!, call, ammo);
  return false;
 }

 static void SendTurret(Thing vehicle, string key, string call, ThingDef? ammo) {
  var turret = Turret(vehicle, key);
  if (turret == null) return;
  switch (call) {
   case "SetTarget": SetTarget!.Invoke(turret, new object[] { LocalTargetInfo.Invalid }); break;
   // Vanilla Vehicles Expanded: its fuel turret reloads at once, without the timer.
   case "ReloadNow": AccessTools.Method(turret.GetType(), "Reload", new[] { typeof(ThingDef), typeof(bool) }).Invoke(turret, new object?[] { null, true }); break;
   case "Reload" when ammo != null: M("VehicleTurret", "Reload", typeof(ThingDef))!.Invoke(turret, new object[] { ammo }); break;
   case "TryClearChamber":
   case "CycleFireMode":
   case "SwitchAutoTarget":
   case "Reload": AccessTools.Method(turret.GetType(), call, Type.EmptyTypes).Invoke(turret, null); break;
  }
 }

 // ---- ammunition a turret loads by itself ----

 /// <summary>The turret whose window draws.</summary>
 internal static object? Editing;

 internal static bool CaptureLoad(object config, ThingDef def, int value, bool enabled) {
  if (Editing == null || !MpApi.MpBridge.Capturing || Get(Editing, "loadConfig") != config || Get(Editing, "vehicle") is not Thing vehicle) return true;
  // The window writes its sliders back every frame: only a change is sent.
  int now = enabled
   ? (bool)AccessTools.Method(config.GetType(), "IsEnabled").Invoke(config, new object[] { def })! ? 1 : 0
   : (int)AccessTools.Method(config.GetType(), "Get").Invoke(config, new object[] { def })!;
  if (now != value) SendLoad(vehicle, (string)Get(Editing, "key")!, def, value, enabled);
  return false;
 }

 static void SendLoad(Thing vehicle, string key, ThingDef def, int value, bool enabled) {
  var turret = Turret(vehicle, key);
  var config = turret == null ? null : Get(turret, "loadConfig");
  if (config == null || def == null) return;
  if (enabled) LoadEnabled!.Invoke(config, new object[] { def, value != 0 });
  else LoadCount!.Invoke(config, new object[] { def, value });
 }

 // ---- power ----

 internal static bool CapturePower(object gizmo) {
  if (!MpApi.MpBridge.Capturing || Get(gizmo, "refuelable") is not ThingComp fuel) return true;
  SendPower(fuel.parent, !(bool)Get(fuel, "Charging")!);
  return false;
 }

 static void SendPower(Thing vehicle, bool connect) {
  var fuel = (vehicle as ThingWithComps)?.AllComps.FirstOrDefault(c => T("CompFueledTravel")!.IsInstanceOfType(c));
  if (fuel != null) AccessTools.Method(fuel.GetType(), connect ? "TryConnectPower" : "DisconnectPower", Type.EmptyTypes).Invoke(fuel, null);
 }

 // ---- the name ----

 internal static void SendIfRenamed(Pawn vehicle, Name? before) {
  var now = vehicle.Name;
  if (ReferenceEquals(now, before)) return;
  vehicle.Name = before;
  SendName(vehicle, now?.ToStringFull ?? "");
 }

 static void SendName(Thing vehicle, string name) {
  if (vehicle is Pawn pawn) pawn.Name = name.Length == 0 ? null : new NameSingle(name);
 }
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTurretCallPatch {
 static bool Prepare() => VehicleControls.TurretCalls().Any();
 static IEnumerable<MethodBase> TargetMethods() => VehicleControls.TurretCalls();
 static bool Prefix(object __instance, MethodBase __originalMethod, object[] __args) =>
  VehicleControls.CaptureTurret(__instance, __originalMethod.Name, __args.Length > 0 ? __args[0] as ThingDef : null);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTurretGizmoPatch {
 static bool Prepare() => VehicleControls.TurretGizmo != null;
 static MethodBase TargetMethod() => VehicleControls.TurretGizmo!;
 static void Prefix() => VehicleControls.DrawingGizmo = true;
 static void Finalizer() => VehicleControls.DrawingGizmo = false;
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleTurretStopPatch {
 static bool Prepare() => VehicleControls.SetTarget != null;
 static MethodBase TargetMethod() => VehicleControls.SetTarget!;
 static bool Prefix(object __instance, LocalTargetInfo __0) =>
  !VehicleControls.DrawingGizmo || __0.IsValid || VehicleControls.CaptureTurret(__instance, "SetTarget", null);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleAmmoWindowPatch {
 static bool Prepare() => VehicleControls.AmmoWindow != null;
 static MethodBase TargetMethod() => VehicleControls.AmmoWindow!;
 static void Prefix(object __instance) => VehicleControls.Editing = AccessTools.Field(__instance.GetType(), "turret")?.GetValue(__instance);
 static void Finalizer() => VehicleControls.Editing = null;
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleLoadCountPatch {
 static bool Prepare() => VehicleControls.LoadCount != null;
 static MethodBase TargetMethod() => VehicleControls.LoadCount!;
 static bool Prefix(object __instance, ThingDef __0, int __1) => VehicleControls.CaptureLoad(__instance, __0, __1, false);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleLoadEnabledPatch {
 static bool Prepare() => VehicleControls.LoadEnabled != null;
 static MethodBase TargetMethod() => VehicleControls.LoadEnabled!;
 static bool Prefix(object __instance, ThingDef __0, bool __1) => VehicleControls.CaptureLoad(__instance, __0, __1 ? 1 : 0, true);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehiclePowerPatch {
 static bool Prepare() => VehicleControls.PowerToggle != null;
 static MethodBase TargetMethod() => VehicleControls.PowerToggle!;
 static bool Prefix(object __instance) => VehicleControls.CapturePower(__instance);
}

[ForMod(ModFixes.VehicleFramework)]
[HarmonyPatch]
static class VehicleNamePatch {
 static bool Prepare() => VehicleControls.NameWindow != null;
 static MethodBase TargetMethod() => VehicleControls.NameWindow!;
 static void Prefix(object __instance, out (Pawn vehicle, Name? name)? __state) =>
  __state = MpApi.MpBridge.Capturing && AccessTools.Field(__instance.GetType(), "vehicle")?.GetValue(__instance) is Pawn vehicle ? (vehicle, vehicle.Name) : null;
 static void Postfix((Pawn vehicle, Name? name)? __state) { if (__state is var (vehicle, name)) VehicleControls.SendIfRenamed(vehicle, name); }
}
}
