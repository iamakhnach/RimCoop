using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Save Our Ship 2.
///  - The heat networks of a ship and its breathable area are rebuilt while frames are drawn, when the tick count happens
///    to divide by 60: on a different tick on every computer. In co-op they are rebuilt right after the map's tick (and once
///    when a map is loaded).
///  - The breathable area is found by its name in this player's language, so a player with another language made a second
///    one. Around the rebuild the area takes the local name and then gets its old one back.
///  - The two sliders (the heat that breaks cloaking, the damage at which a shuttle retreats) are sent to everyone.
///  - Trading with a ship is the host's alone (HostOnlyWindows.AddSolo).
/// Not covered: moving and salvaging a ship.
/// </summary>
internal static class SaveOurShipSupport {
 internal const string PackageId = "kentington.saveourship2";
 const string Breathable = "SoS.Breathable";

 static Type? T(string name) => AccessTools.TypeByName("SaveOurShip2." + name);

 internal static MethodInfo? MapUpdate => T("ShipMapComp") is Type t ? AccessTools.DeclaredMethod(t, "MapComponentUpdate") : null;
 internal static MethodInfo? MapTick => T("ShipMapComp") is Type t ? AccessTools.DeclaredMethod(t, "MapComponentTick") : null;
 internal static MethodInfo? CloakGizmo => T("CloakThresholdGizmo") is Type t ? AccessTools.DeclaredMethod(t, "GizmoOnGUI") : null;
 internal static MethodInfo? RetreatGizmo => T("Vehicles.ShuttleRetreatGizmo") is Type t ? AccessTools.DeclaredMethod(t, "GizmoOnGUI") : null;

 internal static void Register() {
  if (T("Dialog_Pirate") != null) HostOnlyWindows.AddSolo("SaveOurShip2.Dialog_Pirate");
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipSupport), nameof(SetCloakThreshold)));
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(SaveOurShipSupport), nameof(SetRetreatHealth)));
  // Shuttle missions picked on the world map start at once, on the computer of the one who picked.
  if (AccessTools.Method("SaveOurShip2.Vehicles.ShuttleTakeoff:LaunchShuttleToCombatManager") is MethodInfo shuttle) MpApi.MpBridge.SyncMethod(shuttle);
  else Log.Warning("[RimCoop] Save Our Ship 2 has changed: shuttle missions are not synchronized.");
  if (MapUpdate == null || MapTick == null || CloakGizmo == null || RetreatGizmo == null) Log.Warning("[RimCoop] Save Our Ship 2 has changed: some of its support is off.");
 }

 // ---- the rebuild ----

 internal static bool Rebuilding;

 static HashSet<string>? names;
 /// <summary>The area's name in every language of every running mod.</summary>
 static HashSet<string> Names() {
  if (names != null) return names;
  names = new HashSet<string>(StringComparer.Ordinal) { "Breathable" };
  foreach (var pack in LoadedModManager.RunningModsListForReading)
   foreach (var folder in pack.foldersToLoadDescendingOrder) {
    var languages = Path.Combine(folder, "Languages");
    if (!Directory.Exists(languages)) continue;
    foreach (var file in Directory.GetFiles(languages, "*.xml", SearchOption.AllDirectories)) {
     try {
      var text = File.ReadAllText(file);
      if (!text.Contains("<" + Breathable + ">")) continue;
      foreach (var e in XDocument.Parse(text).Descendants(Breathable)) names.Add(e.Value.Trim());
     } catch (Exception e) { Log.Warning("[RimCoop] Could not read " + file + ": " + e.Message); }
    }
   }
  return names;
 }

 internal static void Rebuild(MapComponent ship) {
  var areas = ship.map.areaManager.AllAreas;
  var zone = areas.OfType<Area_Allowed>().FirstOrDefault(a => Names().Contains(a.Label));
  var label = AccessTools.Field(typeof(Area_Allowed), "labelInt");
  var shared = zone == null ? null : (string)label.GetValue(zone)!;
  string local = Breathable.Translate();
  if (zone != null) label.SetValue(zone, local);
  Rebuilding = true;
  try { MapUpdate!.Invoke(ship, null); }
  catch (Exception e) { Log.ErrorOnce("[RimCoop] Save Our Ship 2: rebuilding a ship's networks failed: " + e, 0x52434D62); }
  finally {
   Rebuilding = false;
   if (zone != null) label.SetValue(zone, shared);
   else foreach (var made in areas.OfType<Area_Allowed>().Where(a => a.Label == local)) label.SetValue(made, "Breathable");
  }
 }

 // ---- sliders ----

 static object? Get(object source, string field) => AccessTools.Field(source.GetType(), field)?.GetValue(source);
 static void Set(object target, string field, object value) => AccessTools.Field(target.GetType(), field).SetValue(target, value);

 internal static List<(object thing, float value)> Cloaks(object gizmo) {
  var cloak = Get(gizmo, "cloak")!;
  return ((IEnumerable)Get(Get(cloak, "mapComp")!, "Cloaks")!).Cast<object>().Select(c => (c, (float)Get(c, "breakCloakAtHeat")!)).ToList();
 }

 internal static void SendCloaks(List<(object thing, float value)> before) {
  foreach (var (cloak, old) in before) {
   float now = (float)Get(cloak, "breakCloakAtHeat")!;
   if (now == old) continue;
   foreach (var (other, value) in before) Set(other, "breakCloakAtHeat", value);
   SetCloakThreshold((Thing)cloak, now);
   return;
  }
 }

 static void SetCloakThreshold(Thing cloak, float value) {
  if (cloak == null || !(Get(cloak, "mapComp") is object ship) || !(Get(ship, "Cloaks") is IEnumerable all)) return;
  foreach (var other in all) Set(other, "breakCloakAtHeat", value);
 }

 static ThingComp? Shuttle(Thing thing) => (thing as ThingWithComps)?.AllComps.FirstOrDefault(c => c.GetType().Name == "CompShuttleLauncher");

 internal static List<(object thing, float value)> Shuttles(object gizmo) {
  var list = Find.Selector.SelectedObjectsListForReading.OfType<Thing>().Select(Shuttle).Where(c => c != null).Cast<object>().ToList();
  if (Get(gizmo, "shuttle") is object own && !list.Contains(own)) list.Add(own);
  return list.Select(c => (c, (float)Get(c, "retreatAtHealth")!)).ToList();
 }

 internal static void SendShuttles(List<(object thing, float value)> before) {
  foreach (var (comp, old) in before) {
   float now = (float)Get(comp, "retreatAtHealth")!;
   if (now == old) continue;
   Set(comp, "retreatAtHealth", old);
   SetRetreatHealth(((ThingComp)comp).parent, now);
  }
 }

 static void SetRetreatHealth(Thing shuttle, float value) {
  if (shuttle != null && Shuttle(shuttle) is ThingComp comp) Set(comp, "retreatAtHealth", value);
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipFramePatch {
 static bool Prepare() => SaveOurShipSupport.MapUpdate != null && SaveOurShipSupport.MapTick != null;
 static MethodBase TargetMethod() => SaveOurShipSupport.MapUpdate!;
 static bool Prefix() => !Session.LockstepControllingClock || SaveOurShipSupport.Rebuilding;
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipTickPatch {
 static bool Prepare() => SaveOurShipSupport.MapUpdate != null && SaveOurShipSupport.MapTick != null;
 static MethodBase TargetMethod() => SaveOurShipSupport.MapTick!;
 static void Postfix(MapComponent __instance) {
  if (Session.LockstepControllingClock && Session.InSimulation) SaveOurShipSupport.Rebuild(__instance);
 }
}

/// <summary>A freshly loaded map has no heat networks until the first rebuild: every computer does it as the map is loaded.</summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipLoadPatch {
 static bool Prepare() => SaveOurShipSupport.MapUpdate != null;
 static MethodBase TargetMethod() => AccessTools.Method(typeof(Map), nameof(Map.FinalizeInit));
 static void Postfix(Map __instance) {
  if (Session.LockstepControllingClock && __instance.components.FirstOrDefault(c => c.GetType() == SaveOurShipSupport.MapUpdate!.DeclaringType) is MapComponent ship)
   SaveOurShipSupport.Rebuild(ship);
 }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipCloakSliderPatch {
 static bool Prepare() => SaveOurShipSupport.CloakGizmo != null;
 static MethodBase TargetMethod() => SaveOurShipSupport.CloakGizmo!;
 static void Prefix(object __instance, out List<(object thing, float value)>? __state) => __state = MpApi.MpBridge.Capturing ? SaveOurShipSupport.Cloaks(__instance) : null;
 static void Postfix(List<(object thing, float value)>? __state) { if (__state != null) SaveOurShipSupport.SendCloaks(__state); }
}

[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipRetreatSliderPatch {
 static bool Prepare() => SaveOurShipSupport.RetreatGizmo != null;
 static MethodBase TargetMethod() => SaveOurShipSupport.RetreatGizmo!;
 static void Prefix(object __instance, out List<(object thing, float value)>? __state) => __state = MpApi.MpBridge.Capturing ? SaveOurShipSupport.Shuttles(__instance) : null;
 static void Postfix(List<(object thing, float value)>? __state) { if (__state != null) SaveOurShipSupport.SendShuttles(__state); }
}
}
