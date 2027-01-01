using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Fortified Features Framework: the active protection system shoots a projectile down only if the place is on the
/// player's screen (GenView.ShouldSpawnMotesAt decided the explosion itself, not just its sparks). In the shared
/// game it always does, on every computer.
/// </summary>
[HarmonyPatch]
static class FortifiedInterceptPatch {
 static MethodBase? Target() => AccessTools.TypeByName("Fortified.CompAbilityEffect_ActiveProtectionSystem") is { } type
  ? AccessTools.DeclaredMethod(type, "DoIntercept") : null;

 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var shown = AccessTools.Method(typeof(GenView), nameof(GenView.ShouldSpawnMotesAt), new[] { typeof(Vector3), typeof(Map), typeof(bool) });
  var shared = AccessTools.Method(typeof(FortifiedInterceptPatch), nameof(Shown));
  foreach (var instruction in instructions) {
   if (instruction.Calls(shown)) instruction.operand = shared;
   yield return instruction;
  }
 }

 static bool Shown(Vector3 at, Map map, bool offscreen) => Session.LockstepControllingClock || GenView.ShouldSpawnMotesAt(at, map, offscreen);
}

/// <summary>
/// Fortified keeps the state of the world's air defense up to date whenever somebody asks for it, the screen included:
/// restocking interceptors, alert states of sites, the list of defense nodes and two per-tick caches. Looking must not
/// change them, or only the computer that looked has the change. Outside the simulation they are put back afterwards,
/// and what would have been created is created for the screen only.
/// </summary>
static class FortifiedLook {
 internal static bool Looking => Session.LockstepActive && !Session.InSimulation;
 internal static Type? T(string name) => AccessTools.TypeByName("Fortified." + name);

 internal static (FieldInfo field, object? value)[] Keep(object? instance, Type type, params string[] fields) =>
  fields.Select(f => AccessTools.Field(type, f)).Where(f => f != null).Select(f => (f, (object?)f.GetValue(instance))).ToArray();

 internal static void Restore(object? instance, (FieldInfo field, object? value)[]? state) {
  if (state != null) foreach (var (field, value) in state) field.SetValue(instance, value);
 }
}

[HarmonyPatch]
static class FortifiedSettlementStockPatch {
 static Type? Defense => FortifiedLook.T("WorldComponent_SettlementDefense") is { } t ? AccessTools.Inner(t, "SettlementDefense") : null;
 static MethodBase? Target() => Defense is { } t ? AccessTools.DeclaredMethod(t, "Refresh") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static bool Prefix(object __instance) {
  if (!FortifiedLook.Looking) return true;
  // A stock never filled yet is filled: every computer fills it with the same number.
  if (AccessTools.Property(__instance.GetType(), "State")?.GetValue(__instance) is { } state
   && AccessTools.Field(state.GetType(), "stock") is { } stock && (int)stock.GetValue(state) < 0)
   stock.SetValue(state, Convert.ToInt32(AccessTools.Property(__instance.GetType(), "MaxStock").GetValue(__instance)));
  return false;
 }
}

[HarmonyPatch]
static class FortifiedBaseStockPatch {
 static MethodBase? Target() => FortifiedLook.T("WorldObjectComp_AirDefense") is { } t ? AccessTools.DeclaredMethod(t, "Refresh") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static bool Prefix(object __instance) {
  if (!FortifiedLook.Looking) return true;
  // A stock never filled yet is filled: every computer fills it with the same number.
  var stock = AccessTools.Field(__instance.GetType(), "stock");
  if ((float)stock.GetValue(__instance) < 0f && AccessTools.Property(__instance.GetType(), "Props").GetValue(__instance) is { } props)
   stock.SetValue(__instance, Convert.ToSingle(AccessTools.Field(props.GetType(), "interceptorStock").GetValue(props)));
  return false;
 }
}

[HarmonyPatch]
static class FortifiedAlertStatePatch {
 static MethodBase? Target() => FortifiedLook.T("WorldComponent_FactionAirDefenseAlert") is { } t ? AccessTools.DeclaredMethod(t, "StateFor") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static bool Prefix(object __instance, MapParent parent, bool create, ref object? __result) {
  if (!FortifiedLook.Looking || parent == null || parent.Destroyed || parent.Faction == null || parent.Faction.IsPlayer) return true;
  var sites = (IDictionary)AccessTools.Field(__instance.GetType(), "sites").GetValue(__instance);
  var known = sites.Contains(parent.ID) ? sites[parent.ID] : null;
  if (known != null && ReferenceEquals(AccessTools.Field(known.GetType(), "faction").GetValue(known), parent.Faction)) return true;
  if (known == null && !create) return true;
  var type = FortifiedLook.T("AirDefenseSiteAlert")!;
  var shown = Activator.CreateInstance(type, true)!;
  AccessTools.Field(type, "siteId").SetValue(shown, parent.ID);
  AccessTools.Field(type, "parent").SetValue(shown, parent);
  AccessTools.Method(__instance.GetType(), "Reset", new[] { type, typeof(MapParent) }).Invoke(__instance, new[] { shown, parent });
  __result = shown;
  return false;
 }
}

/// <summary>The list of defense nodes: the screen gets a list of its own, built at most once a second.</summary>
[HarmonyPatch]
static class FortifiedNodesPatch {
 static MethodBase? Target() => FortifiedLook.T("WorldComponent_AirDefenseNetwork") is { } t ? AccessTools.PropertyGetter(t, "Nodes") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static IList? shown;
 static object? owner;
 static float built;

 static bool Prefix(object __instance, ref object? __result) {
  if (!FortifiedLook.Looking) return true;
  if (shown == null || !ReferenceEquals(owner, __instance) || Time.realtimeSinceStartup - built > 1f) {
   var list = (IList)Activator.CreateInstance(AccessTools.Field(__instance.GetType(), "nodes").FieldType)!;
   owner = __instance; shown = list; built = Time.realtimeSinceStartup;
   AccessTools.Method(__instance.GetType(), "BuildNodes").Invoke(__instance, new object[] { list, false });
  }
  __result = shown;
  return false;
 }
}

[HarmonyPatch]
static class FortifiedZonesPatch {
 static Type? Zones => FortifiedLook.T("AirspaceRestrictionUtility");
 static MethodBase? Target() => Zones is { } t ? AccessTools.PropertyGetter(t, "ActiveZones") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;
 static void Prefix(out (FieldInfo, object?)[]? __state) => __state = FortifiedLook.Looking ? FortifiedLook.Keep(null, Zones!, "cacheTick") : null;
 static void Finalizer((FieldInfo, object?)[]? __state) => FortifiedLook.Restore(null, __state);
}

[HarmonyPatch]
static class FortifiedEngagedPatch {
 static MethodBase? Target() => FortifiedLook.T("WorldComponent_AirDefenseNetwork") is { } t
  ? AccessTools.Method(t, "CountEngaged", new[] { typeof(MapParent), typeof(Faction) }) : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;
 // Counted from scratch next time, by whoever asks.
 static void Postfix(object __instance) {
  if (FortifiedLook.Looking) AccessTools.Field(__instance.GetType(), "engagedCacheTick").SetValue(__instance, -1);
 }
}

/// <summary>The count of falling debris, kept for a tick: whoever draws a smoke trail asked for it first. Counted every time.</summary>
[HarmonyPatch]
static class FortifiedDebrisCountPatch {
 static MethodBase? Target() => FortifiedLook.T("MapComponent_InterceptEffects") is { } t ? AccessTools.PropertyGetter(t, "LiveChunks") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;
 static void Prefix(object __instance) {
  if (Session.LockstepActive) AccessTools.Field(__instance.GetType(), "liveChunksTick").SetValue(__instance, -1);
 }
}

/// <summary>
/// "Your route crosses hostile air defense, launch anyway?" came up on every computer when the shared launch ran, and a
/// click on it launched on that computer only. In the shared game the launch goes on and the warning is a message.
/// </summary>
[HarmonyPatch]
static class FortifiedLaunchWarningPatch {
 static MethodBase? Target() => FortifiedLook.T("InterceptRiskUtility") is { } t ? AccessTools.DeclaredMethod(t, "ConfirmOrDefer") : null;
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;

 static bool Prefix(PlanetTile from, PlanetTile to, Faction traveller, bool checkDestination, ref bool __result) {
  if (!Session.LockstepActive || !Session.InSimulation) return true;
  var zones = FortifiedLook.T("AirspaceRestrictionUtility")!;
  var route = AccessTools.Method(zones, "CheckRoute", new[] { typeof(Faction), typeof(PlanetTile), typeof(PlanetTile) })?.Invoke(null, new object[] { traveller, from, to });
  bool crosses = route != null && (bool)AccessTools.Property(route.GetType(), "Restricted").GetValue(route);
  bool defended = checkDestination && AccessTools.DeclaredMethod(FortifiedLook.T("InterceptRiskUtility"), "DefenderAt")?.Invoke(null, new object[] { to, traveller }) != null;
  if (traveller == Faction.OfPlayer && (crosses || defended)) Messages.Message("FFF.BVR.InterceptRiskFooter".Translate(), MessageTypeDefOf.CautionInput, false);
  __result = true;
  return false;
 }
}
}
