using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// Ancot Library. Its sliders and switches are recorded like the game's (ModGizmoSettings); here are the clicks
/// that happen outside a gizmo's drawing or in a window:
///  - the target picked for a turret carried by a pawn or a building's own turret: sent as ancot.turret;
///  - a drone's work mode (float menu) and the auto-repair column of the drones tab: ancot.drone;
///  - delivery, item exchange, royal favour, caravan owner and weapon naming windows move items and change the
///    game with each click: they are the host's alone (HostOnlyWindows.AddSolo).
/// </summary>
internal static class AncotSupport {
 internal const string PackageId = "Ancot.AncotLibrary";

 static Type? T(string name) => AccessTools.TypeByName("AncotLibrary." + name);

 internal static IEnumerable<MethodBase> TurretTargets() => new[] { "Gizmo_TurretGun", "Gizmo_TurretGunBuilding" }
  .Select(n => T(n)).Where(t => t != null)
  .SelectMany(t => AccessTools.GetDeclaredMethods(t!).Where(m => m.Name.StartsWith("<ProcessTargetingInput>", StringComparison.Ordinal) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(LocalTargetInfo)));

 internal static MethodBase? WorkModeClick => T("DroneGizmo")?.GetNestedTypes(AccessTools.all)
  .SelectMany(t => AccessTools.GetDeclaredMethods(t).Where(m => m.Name.StartsWith("<GetWorkModeOptions>", StringComparison.Ordinal) && m.GetParameters().Length == 0 && m.ReturnType == typeof(void)))
  .FirstOrDefault(m => AccessTools.Field(m.DeclaringType, "wm") != null);

 internal static MethodInfo? AutoRepairColumn => T("PawnColumnWorker_DroneAutoRepair") is Type t ? AccessTools.DeclaredMethod(t, "SetValue") : null;

 internal static void Register() {
  foreach (var window in new[] { "Dialog_DeliveryInfo", "Dialog_ItemExchangeInfo", "Dialog_RoyalFavorInfo", "Dialog_AssignWorldObjectOwner_Caravan", "Dialog_NameWeapon" })
   if (T(window) != null) HostOnlyWindows.AddSolo("AncotLibrary." + window);
  // The mech tab's auto-fight column writes its property while it draws.
  if (T("CompMechAutoFight") is Type fight && AccessTools.DeclaredPropertySetter(fight, "AutoFight") is MethodInfo setter) MpApi.MpBridge.SyncMethod(setter);
  else Log.Warning("[RimCoop] Ancot Library has changed: auto-fight is not synchronized.");
  ModSupport.Register("ancot.turret", ApplyTurret);
  ModSupport.Register("ancot.drone", ApplyDrone);
  if (TurretTargets().Count() != 2 || WorkModeClick == null || AutoRepairColumn == null) Log.Warning("[RimCoop] Ancot Library has changed: some of its clicks are not synchronized.");
 }

 static object? Field(object source, string name) => AccessTools.Field(source.GetType(), name)?.GetValue(source);
 static string Number(int n) => n.ToString(CultureInfo.InvariantCulture);

 static ThingComp? Comp(string id, string type) => int.TryParse(id, out int n) && EditAddress.FindThing(n) is ThingWithComps thing ? thing.AllComps.FirstOrDefault(c => c.GetType().FullName == type) : null;

 // ---- turret targets ----

 internal static bool SendTurretTarget(object gizmo, LocalTargetInfo target) {
  if (!MpApi.MpBridge.Capturing || !(Field(gizmo, "comps") is IEnumerable comps)) return true;
  var list = comps.OfType<ThingComp>().ToList();
  if (list.Count == 0) return true;
  var where = target.HasThing ? "#" + Number(target.Thing.thingIDNumber) : Number(target.Cell.x) + "," + Number(target.Cell.z);
  ModSupport.Submit("ancot.turret", list[0].parent.MapHeld, where + "|" + string.Join(";", list.Select(c => Number(c.parent.thingIDNumber) + ":" + c.GetType().FullName)));
  return false;
 }

 static string? ApplyTurret(Intent c) {
  var p = c.Option.Split('|');
  if (p.Length != 2) return "Invalid command";
  LocalTargetInfo target;
  if (p[0].StartsWith("#", StringComparison.Ordinal)) {
   var thing = int.TryParse(p[0].Substring(1), out int id) ? EditAddress.FindThing(id) : null;
   if (thing == null) return "The target is no longer there";
   target = thing;
  } else {
   var xz = p[0].Split(',');
   if (xz.Length != 2 || !int.TryParse(xz[0], out int x) || !int.TryParse(xz[1], out int z)) return "Invalid command";
   target = new IntVec3(x, 0, z);
  }
  foreach (var entry in p[1].Split(';')) {
   var part = entry.Split(':');
   var comp = part.Length == 2 ? Comp(part[0], part[1]) : null;
   if (comp == null) continue;
   AccessTools.Field(comp.GetType(), "currentTarget")?.SetValue(comp, target);
   AccessTools.Field(comp.GetType(), "forcedTarget")?.SetValue(comp, target);
   if (target.Pawn != null && target.Pawn.Downed) AccessTools.Field(comp.GetType(), "isForcetargetDowned")?.SetValue(comp, true);
  }
  return null;
 }

 // ---- drones ----

 static void SendDrones(string what, string value, IEnumerable<ThingComp> drones) {
  var list = drones.ToList();
  ModSupport.Submit("ancot.drone", list.FirstOrDefault()?.parent.MapHeld, what + "|" + value + "|" + string.Join(";", list.Select(d => Number(d.parent.thingIDNumber) + ":" + d.GetType().FullName)));
 }

 internal static bool SendWorkMode(object closure) {
  if (!MpApi.MpBridge.Capturing || !(Field(closure, "wm") is Def mode)) return true;
  var locals = closure.GetType().GetFields(AccessTools.all).Select(f => f.GetValue(closure)).FirstOrDefault(v => v != null && AccessTools.Field(v.GetType(), "powerCell") != null);
  if (locals == null || !(Field(locals, "powerCell") is ThingComp drone)) return true;
  var group = Field(locals, "groupedComps") is IEnumerable others ? others.OfType<ThingComp>() : Enumerable.Empty<ThingComp>();
  SendDrones("mode", mode.defName, new[] { drone }.Concat(group).Distinct().OrderBy(d => d.parent.thingIDNumber));
  return false;
 }

 internal static bool SendAutoRepair(Pawn pawn, bool value) {
  if (!MpApi.MpBridge.Capturing) return true;
  var drone = pawn.AllComps.FirstOrDefault(c => c.GetType().Name == "CompDrone");
  if (drone == null) return true;
  SendDrones("repair", value ? "1" : "0", new[] { drone });
  return false;
 }

 static string? ApplyDrone(Intent c) {
  var p = c.Option.Split('|');
  if (p.Length != 3) return "Invalid command";
  foreach (var entry in p[2].Split(';')) {
   var part = entry.Split(':');
   var drone = part.Length == 2 ? Comp(part[0], part[1]) : null;
   if (drone == null) continue;
   if (p[0] == "repair") { AccessTools.Field(drone.GetType(), "autoRepair")?.SetValue(drone, p[1] == "1"); continue; }
   var field = AccessTools.Field(drone.GetType(), "workMode");
   var mode = field == null ? null : GenDefDatabase.GetDefSilentFail(field.FieldType, p[1], false);
   if (mode == null) return "That work mode does not exist";
   field!.SetValue(drone, mode);
   if (drone.parent is Pawn pawn) pawn.jobs?.StopAll();
  }
  return null;
 }
}

[ForMod(AncotSupport.PackageId)]
[HarmonyPatch]
static class AncotTurretTargetPatch {
 static bool Prepare() => AncotSupport.TurretTargets().Any();
 static IEnumerable<MethodBase> TargetMethods() => AncotSupport.TurretTargets();
 static bool Prefix(object __instance, LocalTargetInfo __0) => AncotSupport.SendTurretTarget(__instance, __0);
}

[ForMod(AncotSupport.PackageId)]
[HarmonyPatch]
static class AncotWorkModePatch {
 static bool Prepare() => AncotSupport.WorkModeClick != null;
 static MethodBase TargetMethod() => AncotSupport.WorkModeClick!;
 static bool Prefix(object __instance) => AncotSupport.SendWorkMode(__instance);
}

[ForMod(AncotSupport.PackageId)]
[HarmonyPatch]
static class AncotAutoRepairPatch {
 static bool Prepare() => AncotSupport.AutoRepairColumn != null;
 static MethodBase TargetMethod() => AncotSupport.AutoRepairColumn!;
 static bool Prefix(Pawn __0, bool __1) => AncotSupport.SendAutoRepair(__0, __1);
}
}
