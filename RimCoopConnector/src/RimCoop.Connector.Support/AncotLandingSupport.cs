using System;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>Ancot Library, aircraft in flight: the landing place picked with the mod's own designator, and the place to fly
/// to (right click on the landing button), stayed on the computer of the player who picked them.</summary>
internal static class AncotLandingSupport {
 static Type? Designator => AccessTools.TypeByName("AncotLibrary.Designator_Land");
 internal static MethodInfo? Place => Designator is Type t ? AccessTools.DeclaredMethod(t, "DesignateSingleCell") : null;
 static MethodInfo? destination;

 internal static void Register() {
  var button = AccessTools.TypeByName("AncotLibrary.Designator_Land");
  var thing = button == null ? null : AccessTools.Field(button, "thing");
  // The aircraft's class is found through its method: the button that opens the designator hands it the aircraft.
  var assembly = button?.Assembly;
  if (assembly != null)
   foreach (var type in AccessTools.GetTypesFromAssembly(assembly))
    if (AccessTools.DeclaredMethod(type, "SetTargetDestination", new[] { typeof(IntVec3) }) is MethodInfo found && AccessTools.DeclaredField(type, "landRotation") != null) destination = found;
  if (thing == null || Place == null || destination == null) { Log.Warning("[RimCoop] Ancot Library has changed: aircraft landing is not synchronized."); return; }
  MpApi.MpBridge.SyncMethod(destination);
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(AncotLandingSupport), nameof(Land)));
 }

 internal static bool CaptureLand(object designator, IntVec3 cell) {
  if (destination == null || !MpApi.MpBridge.Capturing) return true;
  var thing = (Thing)AccessTools.Field(designator.GetType(), "thing").GetValue(designator)!;
  Land(thing, cell, ((Rot4)AccessTools.Field(designator.GetType(), "placingRot").GetValue(designator)!).AsInt);
  Find.DesignatorManager.Deselect();
  return false;
 }

 /// <summary>What the landing button's action does.</summary>
 static void Land(Thing aircraft, IntVec3 cell, int rot) {
  if (aircraft == null || !aircraft.Spawned || destination == null) return;
  var state = AccessTools.Field(aircraft.GetType(), "FlightState");
  state.SetValue(aircraft, Enum.Parse(state.FieldType, "Landing"));
  AccessTools.Field(aircraft.GetType(), "landRotation").SetValue(aircraft, new Rot4(rot));
  destination.Invoke(aircraft, new object[] { cell });
 }
}

[ForMod(AncotSupport.PackageId)]
[HarmonyPatch]
static class AncotLandingPatch {
 static bool Prepare() => AncotLandingSupport.Place != null;
 static MethodBase TargetMethod() => AncotLandingSupport.Place!;
 static bool Prefix(object __instance, IntVec3 __0) => AncotLandingSupport.CaptureLand(__instance, __0);
}
}
