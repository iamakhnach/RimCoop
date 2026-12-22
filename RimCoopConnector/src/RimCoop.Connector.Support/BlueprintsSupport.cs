using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Blueprints. Each player's blueprints (the list in the Blueprints category and the files on disk) stay their own:
/// creating, naming, rotating and saving them runs only on their computer. Placing one sends what is in it, so the
/// others need neither the blueprint nor the file.
/// </summary>
internal static class BlueprintsSupport {
 internal const string PackageId = "Defi.Blueprints.fork";

 static Type? Named(string name) => AccessTools.TypeByName("Blueprints." + name);
 static Type? blueprint, info, designator, creator, availability;

 internal static void Register() {
  blueprint = Named("Blueprint"); info = Named("BuildableInfo"); designator = Named("Designator_Blueprint"); creator = Named("Designator_CreateBlueprint"); availability = Named("Availability");
  if (blueprint == null || info == null || designator == null || creator == null || availability == null) {
   Log.Warning("[RimCoop] Blueprints has changed: placing a blueprint is not synchronized."); return;
  }
  MpApi.MpBridge.SyncMethod(AccessTools.Method(typeof(BlueprintsSupport), nameof(Place)));
  DesignatorHooks.All.Add(Hook);
  foreach (var name in new[] { "Dialog_Rename", "Dialog_NameBlueprint", "Window_EditBlueprint" })
   if (Named(name) is Type window) ModWindowWatch.LeaveAlone(window);
  Log.Message("[RimCoop] Co-op support for Blueprints enabled.");
 }

 static DesignatorHook Hook(Designator d, string method, object[] args) {
  if (d.GetType() == creator) return DesignatorHook.Local;
  if (d.GetType() != designator || method != "DesignateSingleCell" || Find.CurrentMap == null) return DesignatorHook.None;
  var own = AccessTools.Property(designator, "Blueprint").GetValue(d);
  var items = (IList)AccessTools.Method(blueprint, "Contents").Invoke(own, new[] { Enum.Parse(availability!, "Available") })!;
  Place(Find.CurrentMap, (IntVec3)args[0], UnityEngine.Event.current?.shift ?? false, string.Join(";", items.Cast<object>().Select(Encode)));
  d.Finalize(items.Count > 0);
  return DesignatorHook.Handled;
 }

 static T Get<T>(object item, string field) => (T)AccessTools.Field(info, field).GetValue(item)!;

 static string Encode(object item) {
  var p = Get<IntVec3>(item, "_position");
  return string.Join("|", Get<ThingDef?>(item, "_thingDef")?.defName ?? "", Get<ThingDef?>(item, "_stuff")?.defName ?? "", Get<TerrainDef?>(item, "_terrainDef")?.defName ?? "",
   p.x.ToString(CultureInfo.InvariantCulture), p.z.ToString(CultureInfo.InvariantCulture), Get<Rot4>(item, "_rotation").AsInt.ToString(CultureInfo.InvariantCulture));
 }

 /// <summary>The mod's own placement (Designator_Blueprint.DesignateSingleCell) for a blueprint rebuilt from its
 /// contents. <paramref name="plan"/>: Shift, plan marks instead of building.</summary>
 static void Place(Map map, IntVec3 origin, bool plan, string contents) {
  var holder = Activator.CreateInstance(blueprint!)!;
  MapContext.Run(map, () => {
   foreach (var text in contents.Split(new[] { ';' }, StringSplitOptions.RemoveEmptyEntries)) {
    var p = text.Split('|');
    var thing = p[0] == "" ? null : DefDatabase<ThingDef>.GetNamedSilentFail(p[0]);
    var terrain = p[2] == "" ? null : DefDatabase<TerrainDef>.GetNamedSilentFail(p[2]);
    if (thing == null && terrain == null) continue;
    var item = Activator.CreateInstance(info!, holder)!;
    AccessTools.Field(info, "_thingDef").SetValue(item, thing);
    AccessTools.Field(info, "_stuff").SetValue(item, p[1] == "" ? null : DefDatabase<ThingDef>.GetNamedSilentFail(p[1]));
    AccessTools.Field(info, "_terrainDef").SetValue(item, terrain);
    AccessTools.Field(info, "_position").SetValue(item, new IntVec3(int.Parse(p[3], CultureInfo.InvariantCulture), 0, int.Parse(p[4], CultureInfo.InvariantCulture)));
    AccessTools.Field(info, "_rotation").SetValue(item, new Rot4(int.Parse(p[5], CultureInfo.InvariantCulture)));
    var report = AccessTools.Method(info, "CanPlace").Invoke(item, new object[] { origin })!.ToString();
    if (plan && report != "AlreadyPlaced") AccessTools.Method(info, "Plan").Invoke(item, new object[] { origin });
    else if (!plan && report == "CanPlace") AccessTools.Method(info, "Designate").Invoke(item, new object[] { origin });
   }
   return true;
  });
 }
}

/// <summary>"Copy" on selected buildings only makes a blueprint for this player: it is not an order to replay.</summary>
[ForMod(BlueprintsSupport.PackageId)]
[HarmonyPatch]
static class BlueprintsCopyButtonPatch {
 static MethodBase? Method => AccessTools.Method("Blueprints.Command_CreateBlueprintCopyFromSelected:GizmoOnGUI");
 static bool Prepare() => Method != null;
 static MethodBase TargetMethod() => Method!;
 static void Prefix(Command __instance) => GizmoInput.ForceLocal(__instance);
}
}
