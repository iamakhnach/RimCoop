using System;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace RimCoop {
/// <summary>
/// RimCities. In co-op the game's "current map" inside the shared simulation is the same home map for everyone, not the
/// map on a player's screen, and the mod reads it where it means "the city we are in". Its quests also remember things
/// between calls on one computer only, and a player who joined later had nothing remembered.
/// </summary>
static class RimCities {
 internal const string PackageId = "Cabbage.RimCities";
 internal static MethodBase? Method(string name) => AccessTools.Method("Cities." + name);
}

/// <summary>"Assault" is completed by being on the city map; in co-op it is enough that the map is open in the game.</summary>
[ForMod(RimCities.PackageId)]
[HarmonyPatch]
static class RimCitiesAssaultMap {
 static readonly FieldInfo index = AccessTools.Field(typeof(Game), "currentMapIndex");
 static MethodBase? Target => RimCities.Method("Quest_Assault:OnTick");
 static bool Prepare() => Target != null && AccessTools.Field("Cities.Quest_Assault:target") != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(object __instance, out Map? __state) {
  __state = null;
  if (!Session.LockstepControllingClock) return;
  var map = (AccessTools.Field(__instance.GetType(), "target").GetValue(__instance) as MapParent)?.Map;
  if (map == null || ReferenceEquals(map, Find.CurrentMap)) return;
  __state = Find.CurrentMap;
  index.SetValue(Current.Game, checked((sbyte)Find.Maps.IndexOf(map)));
 }

 static void Finalizer(Map? __state) {
  if (__state != null) MapContext.Restore(Current.Game, __state);
 }
}

/// <summary>Trading inside a city offers what the colonists carry: asked about the current map, it vanished from the deal.</summary>
[ForMod(RimCities.PackageId)]
[HarmonyPatch(typeof(TradeDeal), "InSellablePosition")]
static class RimCitiesCarriedGoods {
 [HarmonyPriority(Priority.First)]
 static bool Prefix(Thing t, ref bool __result) {
  if (!Session.LockstepControllingClock || t.Spawned || !TradeSession.Active) return true;
  if (TradeSession.playerNegotiator?.Map?.Parent?.GetType().Namespace != "Cities") return true;
  __result = true;
  return false;
 }
}

/// <summary>
/// The quest check keeps the quest it built until that quest is taken. A kept quest keeps its first random delays, so a
/// computer that had one and a computer that had none went different ways. In co-op every check builds a new one.
/// </summary>
[ForMod(RimCities.PackageId)]
[HarmonyPatch]
static class RimCitiesFreshQuest {
 static MethodBase? Target => RimCities.Method("IncidentWorker_Quest:SetupQuest");
 static bool Prepare() => Target != null && AccessTools.Field("Cities.IncidentWorker_Quest:quest") != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(object __instance) {
  if (Session.LockstepControllingClock) AccessTools.Field(__instance.GetType(), "quest").SetValue(__instance, null);
 }
}

/// <summary>A generator step remembers the last cell it looked at, with the area found on whatever map that was.</summary>
[ForMod(RimCities.PackageId)]
[HarmonyPatch]
static class RimCitiesScatterMemory {
 static MethodBase? Target => RimCities.Method("GenStep_RectScatterer:TryFindScatterCell");
 static bool Prepare() => Target != null && AccessTools.Field("Cities.GenStep_RectScatterer:cachedPos") != null;
 static MethodBase TargetMethod() => Target!;

 static void Prefix(GenStep __instance) {
  if (Session.LockstepControllingClock) AccessTools.Field("Cities.GenStep_RectScatterer:cachedPos").SetValue(__instance, null);
 }
}
}
