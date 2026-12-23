using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>
/// RimWorld 1.6 schedules path jobs at the start of a tick (Map.MapPreTick → PathFinder.PathFinderTick)
/// and only waits for them at the start of the next tick. One of those jobs,
/// <c>PathGridDoorsBlockedJob</c>, runs on a worker thread and reads live game objects (other pawns'
/// positions and jobs, door state) while the main thread keeps ticking and moving them. The result
/// depends on thread timing, so two lockstep peers can compute different paths from the same state
/// (seen in QA run 20261024-123050: a wandering animal took different routes on host and guest).
///
/// While lockstep owns the clock, the scheduled jobs are completed immediately after scheduling, so
/// they see exactly the state at MapPreTick on every peer. Results are still handed out at the start
/// of the next tick, as in vanilla; only the race is removed. Costs some main-thread wait per tick.
/// </summary>
[HarmonyPatch(typeof(PathFinder), nameof(PathFinder.PathFinderTick))]
static class DeterministicPathfindingPatch {
 static readonly Action<PathFinder> forceComplete = AccessTools.MethodDelegate<Action<PathFinder>>(AccessTools.Method(typeof(PathFinder), "ForceCompleteScheduledJobs"));

 static void Postfix(PathFinder __instance) {
  if (Session.LockstepControllingClock) forceComplete(__instance);
 }
}
}

namespace RimCoop {
/// <summary>
/// Map.MapUpdate runs once per rendered frame and, besides drawing, catches up four pieces of
/// simulation state that are recomputed lazily from dirty flags: power nets and connections, the
/// region grid, regions and rooms, and the glow grid. Peers group ticks into frames differently (the
/// host may run three ticks in one frame, a guest applies the same batch in another frame), so in
/// lockstep these recomputations happened after different ticks on different peers. Region layout then
/// differs, and paths built on it differ (QA run 20261024-140037: a colonist took another route), and
/// lighting or power changes would take effect a tick apart.
///
/// While the shared simulation runs, the same four updates are made at the start of every tick, in
/// MapUpdate's order. Whatever a frame recomputes between two ticks is then exactly what the next tick
/// would have recomputed, so every peer sees the same state at every tick.
///
/// The sky is the fifth: SkyManagerUpdate sets the map's current sky and sky glow once per frame from
/// the time of day, weather and conditions, and the simulation reads that glow (outdoor light for
/// rest, darkness, solar power). At x3 the host runs several ticks per frame and the guest groups them
/// differently, so around dawn and dusk the peers saw different light at the same tick (QA run
/// 20261027-193725: Rand use split 8 ticks after switching to x3 at dawn, and an animal later chose
/// another job). The sky is now set at the start of every tick, as SkyManagerUpdate would set it.
/// </summary>
[HarmonyPatch(typeof(TickManager), nameof(TickManager.DoSingleTick))]
static class DeterministicMapUpdatesPatch {
 static readonly Func<SkyManager, SkyTarget> currentSkyTarget = AccessTools.MethodDelegate<Func<SkyManager, SkyTarget>>(AccessTools.Method(typeof(SkyManager), "CurrentSkyTarget"));
 static readonly AccessTools.FieldRef<SkyManager, SkyTarget> curSky = AccessTools.FieldRefAccess<SkyManager, SkyTarget>("curSky");
 static readonly AccessTools.FieldRef<SkyManager, float> curSkyGlow = AccessTools.FieldRefAccess<SkyManager, float>("curSkyGlowInt");

 static void Prefix() {
  if (!Session.InSimulation) return;
  var maps = Find.Maps;
  for (int i = 0; i < maps.Count; i++) {
   var map = maps[i];
   // The game calls this from its frame update, where an error is logged and play goes on. Here it runs inside
   // the shared tick, where an error would stop the session: log it the same way. Every player gets the same one.
   try { map.powerNetManager.UpdatePowerNetsAndConnections_First(); }
   catch (Exception e) { Log.ErrorOnce("[RimCoop] Power net update failed: " + e, 0x52C0A1 ^ map.uniqueID); }
   map.regionGrid.UpdateClean();
   map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
   map.glowGrid.GlowGridUpdate_First();
   var sky = map.skyManager;
   var target = currentSkyTarget(sky);
   curSky(sky) = target;
   curSkyGlow(sky) = target.glow;
  }
 }
}

/// <summary>
/// A wall attachment with no wall (a wall lamp spawned by a cheat) has nothing to take power from; the game
/// reads the missing wall's position and fails.
/// </summary>
[HarmonyPatch(typeof(PowerConnectionMaker), nameof(PowerConnectionMaker.TryConnectToAnyPowerNet))]
static class WallAttachmentPowerPatch {
 static bool Prefix(CompPower pc) =>
  !(pc.parent.Spawned && pc.parent.def.building?.isAttachment == true && GenConstruct.GetWallAttachedTo(pc.parent) == null);
}
}

namespace RimCoop {
/// <summary>
/// Player UI between ticks (right-click menus, tooltips, inspect panels) asks the same questions the
/// simulation asks — can this pawn reach that cell, how dangerous is that region — and RimWorld caches
/// the answers: the reachability cache until regions change, region dangers for the current tick
/// number. Such answers exist on one peer only (QA runs 20261024-152908 and -162056: paths diverged
/// right after the guest built a right-click menu). Clearing them only where the UI touched them would
/// itself make peers differ, so every peer clears the same caches at the same points:
/// the reachability cache before every batch, and region danger caches before every batch that carries
/// commands (commands run before the batch's first tick, at the tick number the UI just used; ticks
/// themselves start a new tick number and recompute dangers anyway).
/// </summary>
static class UiCacheGuard {
 static readonly AccessTools.FieldRef<Region, int> dangersForTick = AccessTools.FieldRefAccess<Region, int>("cachedDangersForTick");
 static readonly AccessTools.FieldRef<int> safeRangesForTick = AccessTools.StaticFieldRefAccess<int>(AccessTools.Field(typeof(Region), "cachedSafeTemperatureRangesForTick"));

 /// <summary>Called by host and guests right before a batch's commands run, inside the simulation.</summary>
 internal static void ForgetUiAnswers(int commands) {
  var maps = Find.Maps;
  for (int i = 0; i < maps.Count; i++) {
   var map = maps[i];
   // Regions are rebuilt incrementally, so their shape depends on how many rebuilds the dirty cells went
   // through. A UI frame between two batches may rebuild them on one peer only; rebuilding here, on every
   // peer, before the batch's commands add their own dirty cells, gives all peers the same two-step history.
   map.regionGrid.UpdateClean();
   map.regionAndRoomUpdater.TryRebuildDirtyRegionsAndRooms();
   map.reachability.ClearCache();
   if (commands > 0) foreach (var region in map.regionGrid.AllRegions_NoRebuild_InvalidAllowed) dangersForTick(region) = -1;
  }
  if (commands > 0) { safeRangesForTick() = -1; ForgetTickCaches(); }
  if (commands > 0) GravEngineCache.Forget();
  WorldTileSearchFreshPatch.NextBatch();
 }

 // Vanilla answers these from a cache for the rest of the tick. A right-click menu fills them on one
 // computer only, and a command run on the same tick (the game is paused) would then read its own answer.
 static void ForgetTickCaches() {
  SetStatic(typeof(GenConstruct), "canGetResourcesCacheTick", -1);
  SetStatic(typeof(WorkGiver_ConstructDeliverResources), "noReachableResourceCacheTick", -1);
  SetStatic(typeof(LargeBuildingCellFinder), "lastCalculatedCandidatesTick", -99999);
  var defs = DefDatabase<WorkGiverDef>.AllDefsListForReading;
  for (int i = 0; i < defs.Count; i++)
   if (defs[i].Worker is WorkGiver_TakeToPen pen) AccessTools.Field(typeof(WorkGiver_TakeToPen), "balanceCalculatorsCachedTick").SetValue(pen, -1);
 }
 static void SetStatic(Type type, string field, int value) => AccessTools.Field(type, field).SetValue(null, value);
}
}

namespace RimCoop {
/// <summary>
/// A pawn keeps its chosen melee verb (with its target and the tick it was chosen) for 60 ticks, and
/// choosing one draws Rand. Player UI asks for it too — the right-click menu builds melee attack options
/// (FloatMenuUtility.GetMeleeAttackAction), tooltips and gizmos call Pawn.TryGetAttackVerb — so on the
/// peer whose player looked, the shared simulation then found a cached verb and skipped two Rand draws
/// the other peers made (QA run 20261025-231449: host drew Pawn_MeleeVerbs.ChooseMeleeVerb at tick 2445,
/// the guest did not, and an animal picked another wander cell). Outside the simulation the call still
/// answers, but the pawn's cache and Rand are put back as they were.
/// </summary>
[HarmonyPatch(typeof(RimWorld.Pawn_MeleeVerbs), nameof(RimWorld.Pawn_MeleeVerbs.TryGetMeleeVerb))]
static class MeleeVerbUiIsolation {
 static readonly AccessTools.FieldRef<RimWorld.Pawn_MeleeVerbs, Verb> verbRef = AccessTools.FieldRefAccess<RimWorld.Pawn_MeleeVerbs, Verb>("curMeleeVerb");
 static readonly AccessTools.FieldRef<RimWorld.Pawn_MeleeVerbs, Thing> targetRef = AccessTools.FieldRefAccess<RimWorld.Pawn_MeleeVerbs, Thing>("curMeleeVerbTarget");
 static readonly AccessTools.FieldRef<RimWorld.Pawn_MeleeVerbs, int> tickRef = AccessTools.FieldRefAccess<RimWorld.Pawn_MeleeVerbs, int>("curMeleeVerbUpdateTick");
 static readonly AccessTools.FieldRef<RimWorld.Pawn_MeleeVerbs, int> terrainTickRef = AccessTools.FieldRefAccess<RimWorld.Pawn_MeleeVerbs, int>("lastTerrainBasedVerbUseTick");
 static readonly AccessTools.FieldRef<RimWorld.Pawn_MeleeVerbs, RimWorld.Pawn_MeleeVerbs_TerrainSource> terrainRef = AccessTools.FieldRefAccess<RimWorld.Pawn_MeleeVerbs, RimWorld.Pawn_MeleeVerbs_TerrainSource>("terrainVerbs");

 internal struct Saved { public bool active; public Verb verb; public Thing target; public int tick, terrainTick; public RimWorld.Pawn_MeleeVerbs_TerrainSource terrain; }

 static void Prefix(RimWorld.Pawn_MeleeVerbs __instance, out Saved __state) {
  __state = default;
  if (!Session.LockstepControllingClock || Session.InSimulation) return;
  __state = new Saved { active = true, verb = verbRef(__instance), target = targetRef(__instance), tick = tickRef(__instance), terrainTick = terrainTickRef(__instance), terrain = terrainRef(__instance) };
  Rand.PushState();
 }

 static Exception? Finalizer(RimWorld.Pawn_MeleeVerbs __instance, Saved __state, Exception? __exception) {
  if (!__state.active) return __exception;
  verbRef(__instance) = __state.verb;
  targetRef(__instance) = __state.target;
  tickRef(__instance) = __state.tick;
  terrainTickRef(__instance) = __state.terrainTick;
  terrainRef(__instance) = __state.terrain;
  Rand.PopState();
  return __exception;
 }
}
}

namespace RimCoop {
/// <summary>
/// StatWorker keeps a short-lived cache of stat values (GetStatValue with cacheStaleAfterTicks): the value
/// computed first is reused until it is that many ticks old. Player UI (inspect pane, tooltips, gizmos,
/// work tab) asks for stats too, so on the peer whose player looked, the shared simulation later read a
/// value computed at another tick than the other peers did — a hauling pawn whose load changed moved at
/// another speed and stood one cell apart (live game, host log 2026-10-31: "pawn.621 host 118,116 |
/// guest 119,116"). Outside the simulation the cache is now neither read nor filled.
/// </summary>
[HarmonyPatch(typeof(RimWorld.StatWorker), nameof(RimWorld.StatWorker.GetValue), new[] { typeof(Thing), typeof(bool), typeof(int) })]
static class StatCacheUiIsolation {
 static readonly AccessTools.FieldRef<RimWorld.StatWorker, System.Collections.IDictionary?> cache = MakeCacheRef();
 static AccessTools.FieldRef<RimWorld.StatWorker, System.Collections.IDictionary?> MakeCacheRef() {
  var field = AccessTools.Field(typeof(RimWorld.StatWorker), "temporaryStatCache");
  return AccessTools.FieldRefAccess<RimWorld.StatWorker, System.Collections.IDictionary?>(field);
 }

 internal struct Saved { public Thing? thing; public object? entry; }

 // Not reading the cache is not enough: the game stores every value it computes, with the current tick.
 static void Prefix(RimWorld.StatWorker __instance, Thing thing, ref int cacheStaleAfterTicks, out Saved __state) {
  __state = default;
  if (thing == null || !Session.LockstepControllingClock || Session.InSimulation) return;
  cacheStaleAfterTicks = -1;
  var values = cache(__instance);
  if (values != null) __state = new Saved { thing = thing, entry = values.Contains(thing) ? values[thing] : null };
 }

 static System.Exception? Finalizer(RimWorld.StatWorker __instance, Saved __state, System.Exception? __exception) {
  var values = __state.thing == null ? null : cache(__instance);
  if (values != null) {
   if (__state.entry == null) values.Remove(__state.thing!);
   else values[__state.thing!] = __state.entry;
  }
  return __exception;
 }
}

/// <summary>The same answer kept by a caravan for 60 ticks: whether it is too heavy to move. Its world panel and
/// gizmos ask every frame.</summary>
[HarmonyPatch(typeof(RimWorld.Planet.Caravan), nameof(RimWorld.Planet.Caravan.ImmobilizedByMass), MethodType.Getter)]
static class CaravanImmobilizedUiIsolation {
 static bool Prefix(RimWorld.Planet.Caravan __instance, ref bool __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  __result = __instance.MassUsage > __instance.MassCapacity;
  return false;
 }
}

/// <summary>A room counts its stats and role the first time it is asked after a change, and keeps the answer. Asked by
/// the interface first, the answer held what the room was like at that moment (filth gone, a thing damaged since), and
/// only on that screen. The interface still gets its answer; the simulation counts such a room again for itself.</summary>
[HarmonyPatch(typeof(Room), "UpdateRoomStatsAndRole")]
static class RoomStatsUiIsolation {
 static readonly AccessTools.FieldRef<Room, bool> dirty = AccessTools.FieldRefAccess<Room, bool>("statsAndRoleDirty");
 static readonly HashSet<Room> seenByUi = new HashSet<Room>();

 static void Postfix(Room __instance) {
  if (Session.LockstepControllingClock && !Session.InSimulation) seenByUi.Add(__instance);
  else seenByUi.Remove(__instance);
 }

 /// <summary>Called on every entry into the shared simulation.</summary>
 internal static void Recount() {
  if (seenByUi.Count == 0) return;
  foreach (var room in seenByUi) dirty(room) = true;
  seenByUi.Clear();
 }
}
}
