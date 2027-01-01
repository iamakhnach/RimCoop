using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace RimCoop {
/// <summary>
/// Some mods keep a computed value on an object for a while ("computed less than N ticks ago") and use it both on
/// screen and in the simulation. Looking at the object then fills the value on one computer at its own moment, and
/// the simulation there goes on with a different one. Outside the simulation these fields are put back to what the
/// simulation left in them as soon as the call returns.
/// </summary>
internal static class InterfaceCache {
 static bool Looking => Session.LockstepActive && !Session.InSimulation;

 internal static void Keep(object instance, out (FieldInfo field, object? value)[]? state, params string[] fields) {
  state = !Looking ? null : fields.Select(f => AccessTools.Field(instance.GetType(), f)).Where(f => f != null).Select(f => (f, (object?)f.GetValue(instance))).ToArray();
 }

 internal static void Restore(object instance, (FieldInfo field, object? value)[]? state) {
  if (state != null) foreach (var (field, value) in state) field.SetValue(instance, value);
 }

 internal static MethodBase? Method(string type, string method) => AccessTools.TypeByName(type) is System.Type t ? AccessTools.DeclaredMethod(t, method) : null;
}

/// <summary>Save Our Ship 2: whether an airlock leads outside, kept for 360 ticks.</summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipAirlockCachePatch {
 static MethodBase? Target => InterfaceCache.Method("SaveOurShip2.Building_ShipAirlock", "Outerdoor");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "outerdoorCheckTick", "isOuterdoorCached");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

/// <summary>Save Our Ship 2: the dodge bonus of a ship, kept for 60 ticks and filled by the dodge chance alert.</summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipEvasionCachePatch {
 static MethodBase? Target => AccessTools.TypeByName("SaveOurShip2.AccuracyCalculator") is System.Type t ? AccessTools.PropertyGetter(t, "ThisMapEvasionScaleFromBuildings") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "thisMapEvasionScaleFromBuildings", "thisMapEvasionCalcTick");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

/// <summary>
/// Save Our Ship 2: drawing a holodeck that nobody has reserved switched it off, only on the computer that had it on
/// screen. Such a holodeck is now left alone and not drawn until the simulation switches it off.
/// </summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipHolodeckPatch {
 static MethodBase? Target => InterfaceCache.Method("SaveOurShip2.CompHolodeck", "PostDraw");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ThingComp __instance) =>
  !Session.LockstepActive || AccessTools.Field(__instance.GetType(), "randomThings").GetValue(__instance) != null
  || __instance.parent.Map.reservationManager.AllReservedThings().Contains(__instance.parent);
}

/// <summary>Combat Extended: mood and break threshold behind the suppression threshold, kept for 30 ticks.</summary>
[ForMod(CombatExtendedSupport.PackageId)]
[HarmonyPatch]
static class CombatExtendedSuppressionCachePatch {
 static MethodBase? Target => AccessTools.TypeByName("CombatExtended.CompSuppressable") is System.Type t ? AccessTools.PropertyGetter(t, "SuppressionThreshold") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "breakThresholdMajorCached", "breakThresholdMajorTickCheck", "currentMoodCached", "currentMoodTickCheck");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

/// <summary>Fortified: the cells an alert scanner can see, refreshed by its own clock; the selection overlay draws them too.</summary>
[ForMod(FortifiedSupport.PackageId)]
[HarmonyPatch]
static class FortifiedScannerCachePatch {
 static MethodBase? Target => InterfaceCache.Method("Fortified.CompAlertScanner", "GetLosCells");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "cachedLosCells", "nextLosCacheTick");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

/// <summary>Ariandel: the randomly chosen way back out of a shroud well, kept for 2500 ticks; its buttons ask for it too.</summary>
[ForMod(AriandelSupport.PackageId)]
[HarmonyPatch]
static class AriandelReturnCellCachePatch {
 static MethodBase? Target => InterfaceCache.Method("AriandelLibrary.MapPortal_ShroudWell", "TryGetReturnDestination");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "cachedReturnMap", "cachedReturnCell", "cachedReturnCellTick");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}

/// <summary>
/// Save Our Ship 2: comfortable temperatures of pawns, remembered for up to 360 ticks in its own patch of the game.
/// Outside the simulation that patch is skipped, so the game computes the value and nothing is remembered.
/// </summary>
[ForMod(SaveOurShipSupport.PackageId)]
[HarmonyPatch]
static class SaveOurShipTemperatureCachePatch {
 static MethodBase? Target => InterfaceCache.Method("SaveOurShip2.FasterComfortableTemperature", "Prefix");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result, ref bool __2) {
  if (!Session.LockstepActive || Session.InSimulation) return true;
  __result = true; // the game's own method runs
  __2 = false; // and its result is not stored
  return false;
 }
}

/// <summary>IRBM: whether a missile threatens the player, worked out once and kept; its alerts ask for it too.</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmIncomingCachePatch {
 static MethodBase? Target => AccessTools.TypeByName("IRBM.WorldObjectComp_Missile") is System.Type t ? AccessTools.PropertyGetter(t, "IsIncoming") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(object __instance, out (FieldInfo, object?)[]? __state) => InterfaceCache.Keep(__instance, out __state, "cachedIsIncoming");
 static void Finalizer(object __instance, (FieldInfo, object?)[]? __state) => InterfaceCache.Restore(__instance, __state);
}
}
