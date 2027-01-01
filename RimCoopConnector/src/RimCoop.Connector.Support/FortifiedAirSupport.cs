using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// Fortified Features Framework: aircraft, artillery and the war room. Their cursors, menus and camera buttons stay with
/// the player who opened them; what they end in is sent to everyone. The buttons drawn over a map being attacked belong
/// to no selected object, so without this their press ran on one computer only.
/// </summary>
internal static class FortifiedAirSupport {
 static Type? T(string name) => AccessTools.TypeByName("Fortified." + name);
 static MethodInfo? M(string type, string name) => T(type) is Type t ? AccessTools.DeclaredMethod(t, name) : null;
 static void Changed(string what) => Log.Warning("[RimCoop] Fortified Features Framework has changed: " + what + " is not synchronized.");
 static object? Get(object source, string name) => AccessTools.Field(source.GetType(), name)?.GetValue(source) ?? AccessTools.Property(source.GetType(), name)?.GetValue(source);
 static MethodInfo Own(string name) => AccessTools.Method(typeof(FortifiedAirSupport), name);

 /// <summary>The methods of a type and of its closures whose compiler name begins with "&lt;method&gt;".</summary>
 internal static IEnumerable<MethodInfo> Lambdas(Type? type, string method) => type == null ? Enumerable.Empty<MethodInfo>()
  : type.GetNestedTypes(AccessTools.all).Concat(new[] { type }).SelectMany(AccessTools.GetDeclaredMethods).Where(m => m.Name.StartsWith("<" + method + ">"));

 internal static void Register() {
  if (T("WorldObject_Aerocraft") != null) {
   foreach (var name in new[] { nameof(SendIntoSite), nameof(SendStrafe), nameof(SendFire), nameof(SendAirToAir), nameof(SetFreeAttack), nameof(SetOrder) })
    MpApi.MpBridge.SyncMethod(Own(name));
   if (M("WorldObject_Aerocraft", "LeaveSite") is MethodInfo leave) MpApi.MpBridge.SyncMethod(leave); else Changed("leaving an attacked site");
   foreach (var name in new[] { "OpenFireMenu", "OpenAirToAirMenu" })
    if (M("WorldObject_Aerocraft", name) is MethodInfo menu) GizmoInput.LocalActions.Add(menu); else Changed(name);
   var cursors = Lambdas(T("WorldObject_Aerocraft"), "SiteMapGizmos").Where(m => IlCalls.Of(m).Any(c => c.Name == "BeginMapTargeting")).ToList();
   foreach (var cursor in cursors) GizmoInput.LocalActions.Add(cursor);
   if (cursors.Count < 2) Changed("the strikes on an attacked site");
  }
  if (T("Command_ArtilleryFire") is Type artillery) {
   GizmoInput.LocalOnly.Add(artillery);
   MpApi.MpBridge.SyncMethod(Own(nameof(StartFire)));
  }
  // A button that only moves the camera: pressed for one player, not for all.
  var looks = Lambdas(T("CompJammer"), "CompGetGizmosExtra").Where(m => IlCalls.Of(m).Any(c => c.Name.StartsWith("TryJump"))).ToList();
  foreach (var look in looks) GizmoInput.LocalActions.Add(look);
  if (T("MapComponent_EWControl") != null)
   foreach (var name in new[] { nameof(SetPower), nameof(SetThrottle), nameof(Silence), nameof(Restore) }) MpApi.MpBridge.SyncMethod(Own(name));
 }

 // ---- aircraft: the store is named by its id, it sits inside the aircraft and not on a map ----

 static Thing? Store(WorldObject craft, int id) {
  if (craft == null || Get(craft, "Comp") is not ThingComp comp || M("AerocraftHardpoints", "Loaded")?.Invoke(null, new object[] { comp }) is not IEnumerable loaded) return null;
  return loaded.Cast<object>().Select(h => Get(h, "store")).OfType<Thing>().FirstOrDefault(t => t.thingIDNumber == id);
 }

 static bool Can(object craft, string check, params object?[] arguments) {
  var method = AccessTools.Method(craft.GetType(), check);
  if (method == null) return true;
  var all = arguments.Concat(new object?[method.GetParameters().Length - arguments.Length]).ToArray();
  if (method.Invoke(craft, all) is not false) return true;
  if (all.OfType<string>().LastOrDefault() is string reason && reason.Length > 0) Messages.Message(reason, MessageTypeDefOf.RejectInput, false);
  return false;
 }

 internal static bool CaptureIntoSite(WorldObject craft, Thing store, IntVec3 aim) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (Can(craft, "CanFireIntoSite", store)) SendIntoSite(craft, store.thingIDNumber, aim);
  return false;
 }

 static void SendIntoSite(WorldObject craft, int store, IntVec3 aim) {
  if (Store(craft, store) is Thing found) M("WorldObject_Aerocraft", "FireIntoSite")!.Invoke(craft, new object?[] { found, aim, null });
 }

 internal static bool CaptureStrafe(WorldObject craft, LocalTargetInfo target, Def? pod) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (Can(craft, "CanOrderStrafe", null, pod)) SendStrafe(craft, target, pod?.defName ?? "");
  return false;
 }

 static void SendStrafe(WorldObject craft, LocalTargetInfo target, string pod) {
  if (craft == null) return;
  var method = M("WorldObject_Aerocraft", "OrderStrafe")!;
  var type = method.GetParameters()[2].ParameterType;
  method.Invoke(craft, new object?[] { target, null, pod.Length == 0 ? null : GenDefDatabase.GetDefSilentFail(type, pod, false) });
 }

 /// <summary>The cursor is closed here: the missile does not exist until the command runs.</summary>
 internal static bool CaptureFire(WorldObject craft, Thing store, GlobalTargetInfo target) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (!Can(craft, "CanFireStore", store) || !Can(craft, "CanFireAt", store, target)) return false;
  SendFire(craft, store.thingIDNumber, target);
  Find.WorldTargeter.StopTargeting();
  return false;
 }

 static void SendFire(WorldObject craft, int store, GlobalTargetInfo target) {
  if (Store(craft, store) is Thing found) M("WorldObject_Aerocraft", "FireStore")!.Invoke(craft, new object?[] { found, target, null, true });
 }

 internal static bool CaptureAirToAir(WorldObject craft, Thing store, object track) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (!Can(craft, "CanFireAirToAir", store) || Get(track, "Self") is not WorldObject aimed) return false;
  SendAirToAir(craft, store.thingIDNumber, aimed);
  Find.WorldTargeter.StopTargeting();
  return false;
 }

 static void SendAirToAir(WorldObject craft, int store, WorldObject aimed) {
  var network = T("WorldComponent_AirDefenseNetwork") is Type n ? Find.World.GetComponent(n) : null;
  if (network == null || aimed == null || Store(craft, store) is not Thing found) return;
  if (AccessTools.Method(network.GetType(), "TrackOf")?.Invoke(network, new object[] { aimed }) is object track)
   M("WorldObject_Aerocraft", "FireAirToAir")!.Invoke(craft, new object?[] { found, track, null });
 }

 internal static bool CaptureFreeAttack(WorldObject craft) {
  if (!MpApi.MpBridge.Capturing) return true;
  SetFreeAttack(craft, !(bool)Get(craft, "freeAttack")!);
  return false;
 }

 static void SetFreeAttack(WorldObject craft, bool on) {
  if (craft != null) AccessTools.Field(craft.GetType(), "freeAttack").SetValue(craft, on);
 }

 // ---- aircraft: the order of a hardpoint, from the tab's menu and its loadouts ----

 /// <summary>The thing on a map that is the aircraft or holds it, and the aircraft's comp.</summary>
 static IEnumerable<(Thing holder, ThingComp comp)> Aircraft() {
  var type = T("CompAerocraft");
  var held = M("AerocraftRefit", "CompOf");
  if (type == null) yield break;
  foreach (var map in Find.Maps)
   foreach (var thing in map.listerThings.AllThings) {
    var comp = (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType() == type) ?? held?.Invoke(null, new object[] { thing }) as ThingComp;
    if (comp != null) yield return (thing, comp);
   }
 }

 internal static bool CaptureOrder(object state, int slot, object kind, string? groupKey, string? groupLabel, Def? pod) {
  if (!MpApi.MpBridge.Capturing) return true;
  var holder = Aircraft().FirstOrDefault(a => ReferenceEquals(AccessTools.Field(a.comp.GetType(), "state").GetValue(a.comp), state)).holder;
  if (holder == null) Session.Notify("This aircraft is not on a map: its order was not changed");
  else SetOrder(holder, slot, Convert.ToInt32(kind), groupKey ?? "", groupLabel ?? "", pod?.defName ?? "");
  return false;
 }

 static void SetOrder(Thing holder, int slot, int kind, string groupKey, string groupLabel, string pod) {
  var comp = Aircraft().FirstOrDefault(a => a.holder == holder).comp;
  if (comp == null || Get(comp, "State") is not object state) return;
  var method = AccessTools.Method(state.GetType(), "SetOrder");
  var parameters = method.GetParameters();
  method.Invoke(state, new object?[] {
   slot, Enum.ToObject(parameters[1].ParameterType, kind), groupKey.Length == 0 ? null : groupKey, groupLabel.Length == 0 ? null : groupLabel,
   pod.Length == 0 ? null : GenDefDatabase.GetDefSilentFail(parameters[4].ParameterType, pod, false) });
 }

 // ---- artillery ----

 internal static bool CaptureStartFire(ThingComp gun, PlanetTile tile) {
  if (!MpApi.MpBridge.Capturing) return true;
  StartFire(gun.parent, tile);
  return false;
 }

 static void StartFire(Thing gun, PlanetTile tile) {
  var comp = (gun as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType() == T("CompArtilleryStrike"));
  if (comp != null) M("CompArtilleryStrike", "StartSustainedFire")!.Invoke(comp, new object[] { tile });
 }

 // ---- the war room tab (its check boxes are sent by the window watch) ----

 static object? Control(Map map) => map == null || T("MapComponent_EWControl") is not Type t ? null : map.GetComponent(t);

 internal static bool CaptureControl(MapComponent control, string method, params object[] arguments) {
  if (!MpApi.MpBridge.Capturing) return true;
  if (method == "SetPower") SetPower(control.map, Convert.ToInt32(arguments[0]), (bool)arguments[1]);
  else if (method == "SetThrottle") SetThrottle(control.map, Convert.ToInt32(arguments[0]), (int)arguments[1]);
  else if (method == "Silence") Silence(control.map);
  else Restore(control.map);
  return false;
 }

 static void Call(Map map, string method, int group = 0, object? second = null) {
  if (Control(map) is not object control || AccessTools.Method(control.GetType(), method) is not MethodInfo m) return;
  m.Invoke(control, m.GetParameters().Length == 0 ? new object[0] : new[] { Enum.ToObject(m.GetParameters()[0].ParameterType, group), second! });
 }

 static void SetPower(Map map, int group, bool on) => Call(map, "SetPower", group, on);
 static void SetThrottle(Map map, int group, int step) => Call(map, "SetThrottle", group, step);
 static void Silence(Map map) => Call(map, "Silence");
 static void Restore(Map map) => Call(map, "Restore");
}

/// <summary>A method of Fortified by type and name, for the patches below.</summary>
abstract class FortifiedPatch {
 protected static MethodBase? Find(string type, string method) => AccessTools.TypeByName("Fortified." + type) is Type t ? AccessTools.DeclaredMethod(t, method) : null;
}

[HarmonyPatch]
class FortifiedIntoSitePatch : FortifiedPatch {
 static bool Prepare() => Find("WorldObject_Aerocraft", "FireIntoSite") != null;
 static MethodBase TargetMethod() => Find("WorldObject_Aerocraft", "FireIntoSite")!;
 static bool Prefix(WorldObject __instance, Thing store, IntVec3 aim, ref Thing? __result, ref string? __2) {
  if (FortifiedAirSupport.CaptureIntoSite(__instance, store, aim)) return true;
  __result = null; __2 = null;
  return false;
 }
}

[HarmonyPatch]
class FortifiedStrafePatch : FortifiedPatch {
 static bool Prepare() => Find("WorldObject_Aerocraft", "OrderStrafe") != null;
 static MethodBase TargetMethod() => Find("WorldObject_Aerocraft", "OrderStrafe")!;
 static bool Prefix(WorldObject __instance, LocalTargetInfo target, ref bool __result, ref string? __1, object __2) {
  if (FortifiedAirSupport.CaptureStrafe(__instance, target, __2 as Def)) return true;
  __result = true; __1 = null;
  return false;
 }
}

[HarmonyPatch]
class FortifiedAirFirePatch : FortifiedPatch {
 static bool Prepare() => Find("WorldObject_Aerocraft", "FireStore") != null;
 static MethodBase TargetMethod() => Find("WorldObject_Aerocraft", "FireStore")!;
 static bool Prefix(WorldObject __instance, Thing store, GlobalTargetInfo target, ref object? __result, ref string? __2) {
  if (FortifiedAirSupport.CaptureFire(__instance, store, target)) return true;
  __result = null; __2 = null;
  return false;
 }
}

[HarmonyPatch]
class FortifiedAirToAirPatch : FortifiedPatch {
 static bool Prepare() => Find("WorldObject_Aerocraft", "FireAirToAir") != null;
 static MethodBase TargetMethod() => Find("WorldObject_Aerocraft", "FireAirToAir")!;
 static bool Prefix(WorldObject __instance, Thing store, object track, ref object? __result, ref string? __2) {
  if (FortifiedAirSupport.CaptureAirToAir(__instance, store, track)) return true;
  __result = null; __2 = null;
  return false;
 }
}

/// <summary>The "attack on its own" switch: the lambda of the button that writes it.</summary>
[HarmonyPatch]
static class FortifiedFreeAttackPatch {
 static IEnumerable<MethodBase> Switches() {
  var type = AccessTools.TypeByName("Fortified.WorldObject_Aerocraft");
  var field = type == null ? null : AccessTools.Field(type, "freeAttack");
  if (field == null) return Enumerable.Empty<MethodBase>();
  return FortifiedAirSupport.Lambdas(type, "SiteMapGizmos").Where(m => m.DeclaringType == type && m.ReturnType == typeof(void) && m.GetParameters().Length == 0
   && PatchProcessor.ReadMethodBody(m).Any(p => p.Key == OpCodes.Stfld && Equals(p.Value, field)));
 }
 static bool Prepare() => Switches().Any();
 static IEnumerable<MethodBase> TargetMethods() => Switches();
 static bool Prefix(WorldObject __instance) => FortifiedAirSupport.CaptureFreeAttack(__instance);
}

[HarmonyPatch]
class FortifiedOrderPatch : FortifiedPatch {
 static bool Prepare() => Find("AerocraftState", "SetOrder") != null;
 static MethodBase TargetMethod() => Find("AerocraftState", "SetOrder")!;
 static bool Prefix(object __instance, int slot, object __1, string? groupKey, string? groupLabel, object? __4) =>
  FortifiedAirSupport.CaptureOrder(__instance, slot, __1, groupKey, groupLabel, __4 as Def);
}

[HarmonyPatch]
class FortifiedArtilleryPatch : FortifiedPatch {
 static bool Prepare() => Find("CompArtilleryStrike", "StartSustainedFire") != null;
 static MethodBase TargetMethod() => Find("CompArtilleryStrike", "StartSustainedFire")!;
 static bool Prefix(ThingComp __instance, PlanetTile tile) => FortifiedAirSupport.CaptureStartFire(__instance, tile);
}

[HarmonyPatch]
static class FortifiedWarRoomPatch {
 static IEnumerable<MethodBase> Methods() => AccessTools.TypeByName("Fortified.MapComponent_EWControl") is Type t
  ? new[] { "SetPower", "SetThrottle", "Silence", "Restore" }.Select(n => (MethodBase?)AccessTools.DeclaredMethod(t, n)).OfType<MethodBase>() : Enumerable.Empty<MethodBase>();
 static bool Prepare() => Methods().Any();
 static IEnumerable<MethodBase> TargetMethods() => Methods();
 static bool Prefix(MapComponent __instance, MethodBase __originalMethod, object[] __args) => FortifiedAirSupport.CaptureControl(__instance, __originalMethod.Name, __args);
}
}
