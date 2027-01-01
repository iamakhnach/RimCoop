using System;
using System.Linq;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.AI;

namespace RimCoop {
/// <summary>
/// More game state the UI changed between ticks, found by qa/UiWriteProbe.cs (QA run 20261027-204017,
/// which listed every game method that wrote saved state outside a tick). Each patch keeps the UI's
/// answer and only removes the side effect, and only while lockstep owns the clock outside a tick.
///
/// PriorityWork.IsPrioritized: the gizmo and inspect pane ask it every frame, and once the 30 000-tick
/// priority has expired the getter clears the pawn's prioritized work, at a frame time that differs
/// between peers. Outside a tick it now answers without clearing; the simulation clears it as before.
/// </summary>
[HarmonyPatch(typeof(PriorityWork), nameof(PriorityWork.IsPrioritized), MethodType.Getter)]
static class PriorityWorkUiIsolation {
 static readonly AccessTools.FieldRef<PriorityWork, IntVec3> cell = AccessTools.FieldRefAccess<PriorityWork, IntVec3>("prioritizedCell");
 static readonly AccessTools.FieldRef<PriorityWork, int> tick = AccessTools.FieldRefAccess<PriorityWork, int>("prioritizeTick");

 static bool Prefix(PriorityWork __instance, ref bool __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  __result = cell(__instance).IsValid && Find.TickManager.TicksGame < tick(__instance) + 30000;
  return false;
 }
}

/// <summary>
/// Job.GetCachedDriver: right-click menus ask whether a pawn can reach a cell (TraverseParms.For), which
/// asks the pawn's job driver, which the job creates and caches on first use. A driver cached by one
/// peer's UI is then the one the simulation uses there. Outside a tick the UI gets a driver but the
/// job's cache is put back as it was.
/// </summary>
[HarmonyPatch(typeof(Job), nameof(Job.GetCachedDriver))]
static class JobDriverUiIsolation {
 static readonly AccessTools.FieldRef<Job, JobDriver> cachedDriver = AccessTools.FieldRefAccess<Job, JobDriver>("cachedDriver");
 static readonly AccessTools.FieldRef<Job, JobDriver>? lastMade = AccessTools.Field(typeof(Job), "lastJobDriverMade") != null ? AccessTools.FieldRefAccess<Job, JobDriver>("lastJobDriverMade") : null;

 internal struct Saved { public bool active; public JobDriver driver, last; }

 static void Prefix(Job __instance, out Saved __state) {
  __state = default;
  if (!Session.LockstepControllingClock || Session.InSimulation) return;
  __state = new Saved { active = true, driver = cachedDriver(__instance), last = lastMade != null ? lastMade(__instance) : null! };
 }

 static Exception? Finalizer(Job __instance, Saved __state, Exception? __exception) {
  if (!__state.active) return __exception;
  cachedDriver(__instance) = __state.driver;
  if (lastMade != null) lastMade(__instance) = __state.last;
  return __exception;
 }
}

/// <summary>
/// Which meditation focus types a pawn can use is remembered the first time anyone asks, and forgotten only
/// on some changes (a title, a trait added or removed, a hediff), not when a gene suppresses a trait. The
/// meditation alerts and the inspect pane ask too, so a peer that had looked held an older answer than one
/// that had not, or than a player who joined later, and the simulation gained psyfocus differently. The
/// simulation now works the answer out each time; the interface keeps the game's cache.
/// </summary>
[HarmonyPatch(typeof(MeditationFocusTypeAvailabilityCache), nameof(MeditationFocusTypeAvailabilityCache.PawnCanUse))]
static class MeditationFocusCacheIsolation {
 static readonly Func<Pawn, MeditationFocusDef, bool> compute = AccessTools.MethodDelegate<Func<Pawn, MeditationFocusDef, bool>>(AccessTools.Method(typeof(MeditationFocusTypeAvailabilityCache), "PawnCanUseInt"));

 static bool Prefix(Pawn p, MeditationFocusDef type, ref bool __result) {
  if (!Session.LockstepControllingClock || !Session.InSimulation) return true;
  __result = compute(p, type);
  return false;
 }
}

/// <summary>
/// The psylink and psychic sensitivity of a pawn are kept for the tick they were first asked in. The
/// psyfocus gizmo asks between ticks, and a command that runs before the next tick then read the older
/// value on that screen alone. Outside a tick the interface works the value out without keeping it.
/// </summary>
[HarmonyPatch(typeof(Pawn_PsychicEntropyTracker))]
static class PsychicEntropyCacheIsolation {
 static readonly AccessTools.FieldRef<Pawn_PsychicEntropyTracker, Pawn> owner = AccessTools.FieldRefAccess<Pawn_PsychicEntropyTracker, Pawn>("pawn");

 [HarmonyPatch(nameof(Pawn_PsychicEntropyTracker.PsychicSensitivity), MethodType.Getter), HarmonyPrefix]
 static bool Sensitivity(Pawn_PsychicEntropyTracker __instance, ref float __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  __result = owner(__instance).GetStatValue(StatDefOf.PsychicSensitivity);
  return false;
 }

 [HarmonyPatch(nameof(Pawn_PsychicEntropyTracker.Psylink), MethodType.Getter), HarmonyPrefix]
 static bool Psylink(Pawn_PsychicEntropyTracker __instance, ref Hediff_Psylink __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  __result = owner(__instance).GetMainPsylinkSource();
  return false;
 }
}

/// <summary>
/// ResearchManager.GetProgress adds a zero entry for a project it has not seen yet. The research tab and
/// the research button's progress bar ask every frame, so the progress dictionaries got new keys, in a
/// different order, on the peer whose player looked. Outside a tick the entries it added are removed
/// again (the answer, zero, is unchanged).
/// </summary>
[HarmonyPatch(typeof(ResearchManager), nameof(ResearchManager.GetProgress))]
static class ResearchProgressUiIsolation {
 static readonly AccessTools.FieldRef<ResearchManager, Dictionary<ResearchProjectDef, float>> progress = AccessTools.FieldRefAccess<ResearchManager, Dictionary<ResearchProjectDef, float>>("progress");
 static readonly AccessTools.FieldRef<ResearchManager, Dictionary<ResearchProjectDef, float>>? knowledge = AccessTools.Field(typeof(ResearchManager), "anomalyKnowledge") != null ? AccessTools.FieldRefAccess<ResearchManager, Dictionary<ResearchProjectDef, float>>("anomalyKnowledge") : null;

 internal struct Saved { public bool active, hadProgress, hadKnowledge; }

 static void Prefix(ResearchManager __instance, ResearchProjectDef proj, out Saved __state) {
  __state = default;
  if (!Session.LockstepControllingClock || Session.InSimulation || proj == null) return;
  __state = new Saved { active = true, hadProgress = progress(__instance)?.ContainsKey(proj) ?? true, hadKnowledge = knowledge == null || (knowledge(__instance)?.ContainsKey(proj) ?? true) };
 }

 static Exception? Finalizer(ResearchManager __instance, ResearchProjectDef proj, Saved __state, Exception? __exception) {
  if (!__state.active) return __exception;
  if (!__state.hadProgress) progress(__instance)?.Remove(proj);
  if (!__state.hadKnowledge && knowledge != null) knowledge(__instance)?.Remove(proj);
  return __exception;
 }
}
}

namespace RimCoop {
/// <summary>
/// Time-to-live caches: a getter returns a stored answer until N ticks have passed and then recomputes
/// it from the current state. The danger rating (101 ticks; the storyteller, gatherings and marriage
/// read it, and the music manager asks every frame), frozen fishing zones and their resource pause
/// (60 ticks), deathrest pause (120 ticks) and an incident worker's can-run check. When the UI asks
/// first, the cache refreshes at a frame time, between ticks, on that peer only, and the simulation then
/// works with an answer from another moment than on the other peers. Found by an IL sweep for getters
/// that compare TicksGame with a stored tick plus a constant and store TicksGame back.
///
/// Outside the shared simulation these getters still answer, but every field of the object they
/// belong to is put back afterwards, so only the simulation's own reads refresh the cache.
/// </summary>
[HarmonyPatch]
static class TtlCacheUiIsolation {
 static readonly Dictionary<Type, System.Reflection.FieldInfo[]> fields = new Dictionary<Type, System.Reflection.FieldInfo[]>();

 static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  var targets = new (string type, string member, bool getter)[] {
   ("Verse.Hediff_Deathrest", "Paused", true),
   ("RimWorld.Zone_Fishing", "AllFishableCellsFrozen", true),
   ("RimWorld.Zone_Fishing", "PausedDueToResourceCount", true),
   ("RimWorld.IncidentWorker", "CanFireNow", false),
   // Odyssey outfit stand: the beauty of what it holds is counted once after a change of contents, with the room as it
   // is at that moment (indoors or not). The beauty overlay of one player counted it earlier than the others.
   ("RimWorld.Building_OutfitStand", "BeautyOffset", true),
   // D-26: colony wealth, recounted when read and more than 5000 ticks old (and always by the history
   // tab). Mood expectations and the history tab read it on one player's screen, so that peer recounted
   // at another tick; quest value, requested items and rewards come from it (QA run 20261028-134502).
   ("RimWorld.WealthWatcher", "RecountIfNeeded", false),
   ("RimWorld.WealthWatcher", "ForceRecount", false),
  };
  foreach (var (typeName, member, getter) in targets) {
   var type = AccessTools.TypeByName(typeName);
   if (type == null) continue;
   var method = getter ? AccessTools.PropertyGetter(type, member) : AccessTools.DeclaredMethod(type, member);
   if (method != null && !method.IsAbstract) yield return method;
  }
 }

 internal static System.Reflection.FieldInfo[] FieldsOf(Type type) {
  if (fields.TryGetValue(type, out var found)) return found;
  var list = new List<System.Reflection.FieldInfo>();
  for (var t = type; t != null && t != typeof(object); t = t.BaseType)
   list.AddRange(t.GetFields(System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly).Where(f => !f.IsInitOnly && !f.IsLiteral));
  return fields[type] = list.ToArray();
 }

 static void Prefix(object __instance, out object?[]? __state) {
  __state = null;
  if (__instance == null || !Session.LockstepControllingClock || Session.InSimulation) return;
  var all = FieldsOf(__instance.GetType());
  __state = new object?[all.Length];
  for (int i = 0; i < all.Length; i++) __state[i] = all[i].GetValue(__instance);
 }

 static Exception? Finalizer(object __instance, object?[]? __state, Exception? __exception) {
  if (__state == null) return __exception;
  var all = FieldsOf(__instance.GetType());
  for (int i = 0; i < all.Length; i++) all[i].SetValue(__instance, __state[i]);
  return __exception;
 }
}
}

namespace RimCoop {
/// <summary>
/// D-26, part two. Inside the shared simulation colony wealth is counted fresh for the current tick
/// whenever it is read (at most once per tick), instead of "if the last count is more than 5000 ticks
/// old". The 5000-tick cache depends on history that differs between peers (when the game was loaded,
/// when a player's screen asked); a count of the current state is the same on every peer.
/// </summary>
[HarmonyPatch(typeof(WealthWatcher), "RecountIfNeeded")]
static class SimWealthRecount {
 static readonly AccessTools.FieldRef<WealthWatcher, float> lastCountTick = AccessTools.FieldRefAccess<WealthWatcher, float>("lastCountTick");
 static readonly System.Reflection.MethodInfo forceRecount = AccessTools.Method(typeof(WealthWatcher), "ForceRecount");

 [HarmonyPriority(Priority.First)]
 static bool Prefix(WealthWatcher __instance) {
  if (!Session.InSimulation || !Session.LockstepControllingClock || Current.ProgramState != ProgramState.Playing) return true;
  if (lastCountTick(__instance) != Find.TickManager.TicksGame) forceRecount.Invoke(__instance, new object[] { false });
  return false;
 }
}

/// <summary>
/// The danger rating is asked every frame by the music: with the cache put back each time it would be counted anew
/// on every frame until the simulation asked. The answer for the interface is kept for half a second instead.
/// </summary>
[HarmonyPatch(typeof(DangerWatcher), nameof(DangerWatcher.DangerRating), MethodType.Getter)]
static class DangerRatingUiIsolation {
 sealed class Memo { public float At = -10f; public StoryDanger Value; }
 static readonly System.Runtime.CompilerServices.ConditionalWeakTable<DangerWatcher, Memo> memos = new System.Runtime.CompilerServices.ConditionalWeakTable<DangerWatcher, Memo>();

 static bool Prefix(DangerWatcher __instance, ref StoryDanger __result, out object?[]? __state) {
  __state = null;
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  if (memos.TryGetValue(__instance, out var memo) && UnityEngine.Time.realtimeSinceStartup - memo.At < 0.5f) { __result = memo.Value; return false; }
  __state = TtlCacheUiIsolation.FieldsOf(typeof(DangerWatcher)).Select(f => f.GetValue(__instance)).ToArray();
  return true;
 }

 static void Postfix(DangerWatcher __instance, StoryDanger __result, object?[]? __state) {
  if (__state == null) return;
  var fields = TtlCacheUiIsolation.FieldsOf(typeof(DangerWatcher));
  for (int i = 0; i < fields.Length; i++) fields[i].SetValue(__instance, __state[i]);
  var memo = memos.GetValue(__instance, _ => new Memo());
  memo.At = UnityEngine.Time.realtimeSinceStartup; memo.Value = __result;
 }
}
}
