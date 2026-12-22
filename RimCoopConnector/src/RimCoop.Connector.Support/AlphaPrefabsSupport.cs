using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// Alpha Prefabs: "Order" in the prefab window makes the package, takes the silver and drops it right from the
/// interface, so in co-op it happened only for the player who pressed it. The press is sent as ap.order and the mod's
/// own OrderPrefab runs on every computer. The command carries what only the ordering player knows: the mod's price
/// and locking settings and the camera cell, which the mod uses when there is no building and no delivery spot.
/// </summary>
internal static class AlphaPrefabsSupport {
 internal const string PackageId = "Sarg.AlphaPrefabs";
 const string OrderKind = "ap.order";

 static readonly Type? window = AccessTools.TypeByName("AlphaPrefabs.Window_Prefab");
 static readonly Type? prefabDef = AccessTools.TypeByName("AlphaPrefabs.PrefabDef");
 static readonly Type? settings = AccessTools.TypeByName("AlphaPrefabs.AlphaPrefabs_Settings");
 static readonly FieldInfo? windowPrefab = window == null ? null : AccessTools.Field(window, "prefab");
 static readonly FieldInfo? windowBuilding = window == null ? null : AccessTools.Field(window, "building");
 internal static readonly MethodInfo? Order = window == null ? null : AccessTools.DeclaredMethod(window, "OrderPrefab");
 internal static readonly MethodInfo? Position = window == null ? null : AccessTools.DeclaredMethod(window, "GetPosition");
 static readonly MethodInfo? check = window == null ? null : AccessTools.DeclaredMethod(window, "CheckModsSilverAndResearch");
 static readonly FieldInfo?[] shared = new[] { "noSilverMode", "noResearchLockingMode", "noModLockingMode", "costMultiplier" }
  .Select(name => settings == null ? null : AccessTools.Field(settings, name)).ToArray();

 internal static bool Available => windowPrefab != null && windowBuilding != null && prefabDef != null && Order != null && Position != null && check != null && shared.All(f => f != null);

 /// <summary>Set while an order is replayed: the ordering player's camera cell.</summary>
 internal static IntVec3? Camera;

 internal static void Register() { if (Available) ModSupport.Register(OrderKind, Apply); }

 static bool Allowed(object instance) {
  var args = new object?[] { null };
  return (bool)check!.Invoke(instance, args);
 }

 /// <summary>The player's order: sent instead of run.</summary>
 internal static bool Send(Window instance, Def? variation, string? variationName) {
  if (!MpApi.MpBridge.Capturing) return true;
  // Refused here: the mod's own method shows why and changes nothing.
  if (!Allowed(instance)) return true;
  var prefab = windowPrefab!.GetValue(instance) as Def;
  var building = windowBuilding!.GetValue(instance) as Thing;
  var map = building?.Map ?? Find.CurrentMap;
  if (prefab == null || map == null) return true;
  var camera = Find.CameraDriver.MapPosition;
  var fields = new List<string> {
   prefab.defName, variation?.defName ?? "", (building?.thingIDNumber ?? -1).ToString(CultureInfo.InvariantCulture),
   camera.x.ToString(CultureInfo.InvariantCulture), camera.z.ToString(CultureInfo.InvariantCulture),
   (bool)shared[0]!.GetValue(null) ? "1" : "0", (bool)shared[1]!.GetValue(null) ? "1" : "0", (bool)shared[2]!.GetValue(null) ? "1" : "0",
   ((float)shared[3]!.GetValue(null)).ToString("R", CultureInfo.InvariantCulture),
   variationName ?? "" };
  ModSupport.Submit(OrderKind, map, string.Join("\n", fields));
  instance.Close();
  return false;
 }

 static string? Apply(Intent c) {
  var p = c.Option.Split(new[] { '\n' }, 10);
  if (p.Length != 10 || !int.TryParse(p[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var id)
      || !int.TryParse(p[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var x) || !int.TryParse(p[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var z)
      || !float.TryParse(p[8], NumberStyles.Float, CultureInfo.InvariantCulture, out var cost)) return "Invalid command";
  var map = Find.Maps.FirstOrDefault(m => m.uniqueID.ToString() == c.Map);
  var prefab = GenDefDatabase.GetDef(prefabDef!, p[0], false);
  var building = id < 0 ? null : map?.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == id);
  var layout = Order!.GetParameters()[0].ParameterType;
  var variation = p[1].Length == 0 ? null : GenDefDatabase.GetDef(layout, p[1], false);
  if (map == null || prefab == null || id >= 0 && building == null || p[1].Length > 0 && variation == null) return "The prefab can no longer be ordered";
  var own = shared.Select(f => f!.GetValue(null)).ToArray();
  try {
   shared[0]!.SetValue(null, p[5] == "1");
   shared[1]!.SetValue(null, p[6] == "1");
   shared[2]!.SetValue(null, p[7] == "1");
   shared[3]!.SetValue(null, cost);
   Camera = new IntVec3(x, 0, z);
   return MapContext.Run<string?>(map, () => {
    var instance = (Window)Activator.CreateInstance(window!, prefab, building);
    if (!Allowed(instance)) return "The prefab can no longer be ordered";
    Order.Invoke(instance, new object?[] { variation, p[9] });
    return null;
   });
  } catch (TargetInvocationException e) { return "Ordering failed: " + (e.InnerException?.Message ?? e.Message); }
  finally {
   for (int i = 0; i < shared.Length; i++) shared[i]!.SetValue(null, own[i]);
   Camera = null;
  }
 }
}

[ForMod(AlphaPrefabsSupport.PackageId)]
[HarmonyPatch]
static class AlphaPrefabsOrderPatch {
 static bool Prepare() => AlphaPrefabsSupport.Available;
 static MethodBase TargetMethod() => AlphaPrefabsSupport.Order!;
 static bool Prefix(Window __instance, Def? __0, string? __1) => AlphaPrefabsSupport.Send(__instance, __0, __1);
}

/// <summary>Without a delivery spot or a building the mod drops the package where the camera looks.</summary>
[ForMod(AlphaPrefabsSupport.PackageId)]
[HarmonyPatch]
static class AlphaPrefabsCameraPatch {
 static bool Prepare() => AlphaPrefabsSupport.Available;
 static MethodBase TargetMethod() => AlphaPrefabsSupport.Position!;
 static bool Prefix(Thing? __0, Map __1, ref IntVec3 __result) {
  if (AlphaPrefabsSupport.Camera is not IntVec3 camera || __0 != null) return true;
  var spot = DefDatabase<ThingDef>.GetNamedSilentFail("AP_PrefabDeliverySpot");
  if (spot != null && __1.listerThings.ThingsOfDef(spot).Count > 0) return true;
  __result = camera.ClampInsideMap(__1);
  return false;
 }
}
}
