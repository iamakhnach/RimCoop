using System.Reflection;
using System.Runtime.CompilerServices;
using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>Launching a caravan's shuttle: the destination and the arrival menu run on this computer, the launch is shared.</summary>
[HarmonyPatch(typeof(CaravanShuttleUtility), nameof(CaravanShuttleUtility.LaunchShuttle))]
static class CaravanShuttleLaunchPatch {
 static bool Prefix(Caravan caravan, PlanetTile destinationTile, TransportersArrivalAction? arrivalAction) {
  if (!SharedCalls.Capturing) return true;
  Find.WorldTargeter.StopTargeting();
  string? action = arrivalAction == null ? "" : JobSync.EncodeFields(arrivalAction);
  if (action == null) Session.Notify("This transport arrival option cannot be synchronized");
  else SharedCalls.LaunchCaravanShuttle(caravan, destinationTile, Convert.ToBase64String(System.Text.Encoding.UTF8.GetBytes(action)));
  return false;
 }
}

/// <summary>The caravan's mass is remembered by its items without their amounts, so the answer depended on who had looked
/// at the caravan before. Inside the shared simulation it is always counted.</summary>
[HarmonyPatch(typeof(CaravanShuttleUtility), "GetCaravanShuttleMass")]
static class CaravanShuttleMassPatch {
 static readonly AccessTools.FieldRef<int> cached = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(CaravanShuttleUtility), "cachedCaravanItemsHash"));
 static void Prefix() { if (Session.InSimulation) cached() = -1; }
}

/// <summary>The outfit stand's tab drops an item on a cell it picks at random right there.</summary>
[HarmonyPatch(typeof(Building_OutfitStand), nameof(Building_OutfitStand.TryDrop))]
static class OutfitStandDropPatch {
 static bool Prefix(Building_OutfitStand __instance, Thing thing, ref Thing? dropped, ref bool __result) {
  if (!SharedCalls.Capturing) return true;
  dropped = null;
  __result = false;
  SharedCalls.DropFromOutfitStand(__instance, thing);
  return false;
 }
}

/// <summary>The thruster's inspect text recounts what blocks it and whether it is outdoors, and relinks it to the grav
/// engine; so does asking whether it can be active. Only the peer with the thruster selected did that, and the launch
/// then counted different thrusters. Outside the shared simulation the interface shows what the simulation last counted
/// (on its own rare tick).</summary>
static class ThrusterUiRead {
 internal static int Depth;
 internal static bool Guard => Session.LockstepControllingClock && !Session.InSimulation && Current.ProgramState == ProgramState.Playing;
}

[HarmonyPatch]
static class ThrusterUiReadPatch {
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(CompGravshipThruster), nameof(CompGravshipThruster.CompInspectStringExtra));
  yield return AccessTools.PropertyGetter(typeof(CompGravshipThruster), nameof(CompGravshipThruster.CanBeActive));
 }
 static void Prefix(out bool __state) { __state = ThrusterUiRead.Guard; if (__state) ThrusterUiRead.Depth++; }
 static Exception? Finalizer(bool __state, Exception? __exception) { if (__state) ThrusterUiRead.Depth--; return __exception; }
}

[HarmonyPatch]
static class ThrusterRecountPatch {
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(CompGravshipThruster), "RecalculateBlocked");
  yield return AccessTools.Method(typeof(CompGravshipThruster), "RecalculateOutdoors");
 }
 static bool Prefix() => ThrusterUiRead.Depth == 0;
}

/// <summary>"Refuel from cargo" asks for an amount and then adds exactly that much, whatever is still in the cargo by then:
/// two answers to two such windows gave the second load of fuel for free. Each answer is cut to what the cargo and the
/// tank still hold.</summary>
[HarmonyPatch]
static class ShuttleRefuelPatch {
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() =>
  Confirmations(typeof(Building_PassengerShuttle), "<GetGizmos>").Concat(Confirmations(typeof(Caravan), "<GetRefuelGizmo>"));

 static IEnumerable<System.Reflection.MethodBase> Confirmations(Type owner, string prefix) =>
  owner.GetNestedTypes(System.Reflection.BindingFlags.NonPublic).Where(t => t.Name.Contains("DisplayClass"))
   .SelectMany(t => AccessTools.GetDeclaredMethods(t))
   .Where(m => m.Name.StartsWith(prefix, StringComparison.Ordinal) && m.ReturnType == typeof(void) && m.GetParameters() is { Length: 1 } p && p[0].ParameterType == typeof(int));

 static readonly System.Reflection.MethodInfo fuelInShuttle = AccessTools.Method(typeof(Building_PassengerShuttle), "FuelInShuttle");

 static bool Prefix(object __instance, ref int __0) {
  var owner = AccessTools.Field(__instance.GetType(), "<>4__this")?.GetValue(__instance);
  var caravan = owner as Caravan;
  var shuttle = caravan?.Shuttle ?? owner as Building_PassengerShuttle;
  if (shuttle == null) return owner == null;
  float cargo = caravan != null ? CaravanShuttleUtility.FuelInCaravan(caravan) : (float)fuelInShuttle.Invoke(shuttle, null);
  __0 = Math.Min(__0, Mathf.FloorToInt(Math.Min(cargo, shuttle.MaxFuelLevel - shuttle.FuelLevel)));
  return __0 > 0;
 }
}

/// <summary>Merging was chosen (and, with two shuttles, confirmed) some time before every peer carries it out: the
/// caravans may have moved apart since.</summary>
[HarmonyPatch(typeof(CaravanMergeUtility), "MergeCaravans")]
static class MergeCaravansCheckPatch {
 // The game measures by the drawn position, which every screen smooths by its own frames: here the position comes from
 // the caravan's path, the same on every peer.
 static bool Close(Caravan a, Caravan b) {
  if (a.Tile == b.Tile) return true;
  float near = Find.WorldGrid.AverageTileSize * 0.5f;
  return (CaravanTweenerUtility.PatherTweenedPosRoot(a) - CaravanTweenerUtility.PatherTweenedPosRoot(b)).sqrMagnitude < near * near;
 }
 static void Prefix(List<Caravan> caravans) {
  if (CallSync.Replaying == 0) return;
  if (caravans.Count < 2 || caravans.Any(c => c.Destroyed || !c.IsPlayerControlled || c != caravans[0] && !Close(caravans[0], c)))
   throw new SharedCalls.Refused("This choice is no longer available");
 }
}

/// <summary>The game opens the gravship naming window from whatever first reads the platform: the tick on one computer, the
/// inspect pane or the map drawing on another, and whether it was shown is not saved. The window makes up a name from the
/// shared random numbers when it is built, so only some computers moved them. The name now comes from its own seed.</summary>
[HarmonyPatch(typeof(Dialog_NamePlayerGravship), MethodType.Constructor, typeof(Building_GravEngine))]
static class GravshipNameRandPatch {
 static void Prefix(Building_GravEngine engine, out bool __state) {
  __state = Session.LockstepControllingClock && Find.TickManager != null;
  if (__state) Rand.PushState(Gen.HashCombineInt(engine.thingIDNumber, Find.TickManager.TicksGame));
 }
 static void Finalizer(bool __state) { if (__state) Rand.PopState(); }
}

/// <summary>The gravship's platform is worked out by whoever asks first: on one computer the interface does it right after
/// a change, on another the simulation may not ask for a long time, when the engine's support has already changed. The
/// engine now works it out on its own tick.</summary>
[HarmonyPatch(typeof(Building_GravEngine), "Tick")]
static class GravEnginePlatformPatch {
 static void Postfix(Building_GravEngine __instance) {
  if (Session.LockstepControllingClock && __instance.substructureDirty && __instance.Spawned) _ = __instance.ValidSubstructure;
 }
}

/// <summary>The launch ritual remembers for one tick who can reach the ship. Its window fills that memory on the screen of
/// the player who has it open, so the shared simulation forgets what the interface put there.</summary>
[HarmonyPatch(typeof(RitualBehaviorWorker_GravshipLaunch), "CanReachGravship")]
static class GravshipReachCachePatch {
 static readonly AccessTools.FieldRef<RitualBehaviorWorker_GravshipLaunch, int> cacheTick = AccessTools.FieldRefAccess<RitualBehaviorWorker_GravshipLaunch, int>("cacheTick");
 static readonly HashSet<RitualBehaviorWorker_GravshipLaunch> filledByUi = new HashSet<RitualBehaviorWorker_GravshipLaunch>();
 static void Prefix(RitualBehaviorWorker_GravshipLaunch __instance) {
  if (!Session.LockstepControllingClock) return;
  if (!Session.InSimulation) filledByUi.Add(__instance);
  else if (filledByUi.Remove(__instance)) cacheTick(__instance) = -1;
 }
}

/// <summary>"The grav engine of this map" is remembered for one tick, and the interface asks between ticks: a command of
/// the same tick then read, on one computer only, the answer from before it. The shared simulation starts without it.</summary>
static class GravEngineCache {
 static readonly AccessTools.FieldRef<int>? tick = AccessTools.Field(typeof(GravshipUtility), "lastCachedEngineTick") is { } f ? AccessTools.StaticFieldRefAccess<int>(f) : null;
 internal static void Forget() { if (ModsConfig.OdysseyActive && tick != null) tick() = -1; }
}

/// <summary>A ship part remembers the engines of its map for one tick too: what the interface asked is not kept.</summary>
[HarmonyPatch(typeof(CompGravshipFacility), nameof(CompGravshipFacility.CanBeActive), MethodType.Getter)]
static class GravFacilityUiReadPatch {
 static readonly AccessTools.FieldRef<CompGravshipFacility, int> tick = AccessTools.FieldRefAccess<CompGravshipFacility, int>("lastGotEnginesTick");
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Postfix(CompGravshipFacility __instance) {
  if (Session.LockstepControllingClock && !Session.InSimulation) tick(__instance) = -1;
 }
}

/// <summary>The world tile search keeps what it knows about every tile. A change dirties that tile alone, though whether
/// a neighbour may take a settlement changes too, and the interface of one player builds or marks it at its own moment.
/// The first search of a shared batch builds it anew, so every computer picks from the same list.</summary>
[HarmonyPatch]
static class WorldTileSearchFreshPatch {
 static int batch;
 static readonly ConditionalWeakTable<FastTileFinder, object> built = new ConditionalWeakTable<FastTileFinder, object>();
 /// <summary>Called by every peer at the start of a batch.</summary>
 internal static void NextBatch() => batch++;
 static bool Prepare() => ModsConfig.OdysseyActive;
 static IEnumerable<MethodBase> TargetMethods() => AccessTools.GetDeclaredMethods(typeof(FastTileFinder)).Where(m => m.Name == "Query" || m.Name == "Closest");
 static void Prefix(FastTileFinder __instance) {
  if (!Session.InSimulation || !Session.LockstepControllingClock) return;
  if (built.TryGetValue(__instance, out var at) && (int)at == batch) return;
  built.Remove(__instance);
  built.Add(__instance, batch);
  __instance.DirtyCache();
 }
}

/// <summary>The wrecked gravship quest remembers, for as long as the program runs, whether the scenario switches the
/// mechanoid signal off: a player who had another game open before kept that game's answer. Asked anew each time.</summary>
[HarmonyPatch]
static class WreckageScenarioPatch {
 static readonly FieldInfo? remembered = AccessTools.Field(typeof(RimWorld.QuestGen.QuestNode_Root_Gravship_Wreckage), "scenarioMechSignalDisabled");
 static MethodBase TargetMethod() => AccessTools.PropertyGetter(typeof(RimWorld.QuestGen.QuestNode_Root_Gravship_Wreckage), "ScenarioMechSignalDisabled");
 static bool Prepare() => ModsConfig.OdysseyActive && remembered != null;
 static void Prefix(object __instance) => remembered!.SetValue(__instance, null);
}

/// <summary>The gravcore stockpile keeps the hatches it placed on the generator itself and never forgets them, so a player
/// who had generated such a map before places the next one's hatches elsewhere. Each map starts with none.</summary>
[HarmonyPatch(typeof(GenStep_AncientStockpile_Gravcore), nameof(GenStep_AncientStockpile_Gravcore.Generate))]
static class GravcoreHatchListPatch {
 static readonly FieldInfo? hatches = AccessTools.Field(typeof(GenStep_AncientStockpile_Gravcore), "hatches");
 static bool Prepare() => ModsConfig.OdysseyActive && hatches != null;
 static void Prefix(GenStep_AncientStockpile_Gravcore __instance) => (hatches!.GetValue(__instance) as List<Thing>)?.Clear();
}

/// <summary>Which metal a mineral-rich tile holds comes from noise seeded by the world, built once and kept on the tile
/// mutator for as long as the program runs: a player who had another world open before generated another metal.
/// Built from the current world every time it is asked for; some biomes keep the same kind of noise.</summary>
[HarmonyPatch]
static class WorldSeededNoisePatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(TileMutatorWorker_MineralRich), "GetMineableThingDefForTile");
  yield return AccessTools.Method(typeof(BiomeWorker_LavaField), "AllowedAt");
  yield return AccessTools.Method(typeof(BiomeWorker_Scarlands), "NoiseAt");
  yield return AccessTools.Method(typeof(BiomeWorker_GlacialPlain), "NoiseAt");
 }
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix(object __instance) => AccessTools.Field(__instance.GetType(), "perlin")?.SetValue(__instance, null);
}

/// <summary>Ancient vents remember, per map number and tick, whether they rolled a switch, and keep it across games:
/// a player who had another game open could skip a roll the others make. Every game starts with nothing remembered.</summary>
[HarmonyPatch]
static class AncientVentMemoryPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(Game), nameof(Game.LoadGame));
  yield return AccessTools.Method(typeof(Game), nameof(Game.InitNewGame));
 }
 static bool Prepare() => ModsConfig.OdysseyActive;
 static void Prefix() {
  foreach (var name in new[] { "sharedLastCheckMtbTickPerMap", "sharedLastMtbCheckDidOccurPerMap" })
   (AccessTools.Field(typeof(CompAncientVent), name)?.GetValue(null) as System.Collections.IDictionary)?.Clear();
 }
}

/// <summary>Seasonal flooding looked at the season of the world tile selected on this screen, not of its own map (a mistake of the game).</summary>
[HarmonyPatch(typeof(IncidentWorker_SeasonalFlooding), "CanFireNowSub")]
static class SeasonalFloodingPatch {
 static bool Prefix(IncidentParms parms, ref bool __result) {
  var map = (Map)parms.target;
  __result = false;
  if (map.TileInfo is SurfaceTile tile && !tile.Rivers.NullOrEmpty() && map.mapTemperature.OutdoorTemp >= -7f) {
   var season = GenDate.Season(Find.TickManager.TicksGame, Find.WorldGrid.LongLatOf(map.Tile));
   __result = season == Season.Spring || season == Season.PermanentSummer;
  }
  return false;
 }
}

/// <summary>A statue without a subject picks one when it is first drawn, on whichever screen shows it first.</summary>
[HarmonyPatch(typeof(CompStatue), nameof(CompStatue.DrawAt))]
static class StatueSubjectPatch {
 static readonly AccessTools.FieldRef<CompStatue, Name> subject = AccessTools.FieldRefAccess<CompStatue, Name>("name");
 static readonly System.Reflection.MethodInfo choose = AccessTools.Method(typeof(CompStatue), "InitializeAsFactionLeaderStatue");
 static bool Prefix(CompStatue __instance) {
  if (!Session.LockstepControllingClock || __instance.Active || subject(__instance) != null) return true;
  if (SharedCalls.Capturing && !NativeInputEvent.PaintedRecently("statue:" + __instance.parent.thingIDNumber)) SharedCalls.ChooseStatueSubject(__instance);
  return false;
 }
 internal static void Choose(CompStatue statue) { if (!statue.Active && subject(statue) == null) choose.Invoke(statue, null); }
}

/// <summary>The "left to load" list on the tabs of a portal and of a transporter: taking an entry off it.</summary>
[HarmonyPatch]
static class LeftToLoadPatch {
 static readonly Type[] tabs = { typeof(ITab_ContentsMapPortal), typeof(ITab_ContentsTransporter) };
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() => tabs.Select(t => AccessTools.Method(t, "OnDropToLoadThing"));
 static readonly System.Reflection.MethodInfo selected = AccessTools.PropertyGetter(typeof(ITab), "SelThing");

 static List<TransferableOneWay>? ListOf(Thing owner) => owner is MapPortal portal ? portal.leftToLoad : owner.TryGetComp<CompTransporter>()?.leftToLoad;

 static bool Prefix(ITab __instance, TransferableOneWay t, int count) {
  if (!SharedCalls.Capturing) return true;
  if (selected.Invoke(__instance, null) is Thing owner && ListOf(owner)?.IndexOf(t) is int index && index >= 0) SharedCalls.TakeOffLoadList(owner, index, t.ThingDef, count);
  return false;
 }

 internal static void Apply(Thing owner, int index, ThingDef def, int count) {
  var list = ListOf(owner);
  if (list == null || index < 0 || index >= list.Count || list[index].ThingDef != def || count < 1 || count > list[index].CountToTransfer) throw new SharedCalls.Refused("This choice is no longer available");
  var tab = Activator.CreateInstance(owner is MapPortal ? typeof(ITab_ContentsMapPortal) : typeof(ITab_ContentsTransporter), true);
  GizmoInput.WithSelection(EditAddress.Of(owner)!, () => AccessTools.Method(tab.GetType(), "OnDropToLoadThing").Invoke(tab, new object[] { list[index], count }));
 }
}

/// <summary>The portal's tab takes every hauler to a transporter for its own and stops with an error (a mistake of the game).</summary>
[HarmonyPatch(typeof(ITab_ContentsMapPortal), "EndJobForEveryoneHauling")]
static class PortalHaulersPatch {
 static bool Prefix(ITab_ContentsMapPortal __instance, TransferableOneWay t) {
  var portal = __instance.Portal;
  if (portal?.Map == null) return false;
  foreach (var pawn in portal.Map.mapPawns.AllPawnsSpawned.ToList())
   if (pawn.jobs?.curDriver is JobDriver_HaulToPortal driver && driver.MapPortal == portal && driver.ThingToCarry != null && driver.ThingToCarry.def == t.ThingDef)
    pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
  return false;
 }
}
}
