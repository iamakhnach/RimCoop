using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using RimWorld;
using Verse;
using Verse.Grammar;

namespace RimCoop {
/// <summary>
/// Names and generated texts depend on the language: it has its own rules and word lists, so a name or a title
/// takes a different number of values from <see cref="Rand"/> on a computer with another language, and everything
/// drawn after it differs. Inside the shared simulation such a generation takes exactly one value from the shared
/// stream and does its own drawing from a stream seeded with it. The texts may differ between players; the shared
/// stream after them does not. Found by reading the code; not reproduced with two languages.
/// </summary>
[HarmonyPatch]
static class LanguageRandIsolation {
 static IEnumerable<MethodBase> TargetMethods() =>
  AccessTools.GetDeclaredMethods(typeof(GrammarResolver)).Where(m => m.Name == "Resolve" && m.IsPublic)
   .Concat(AccessTools.GetDeclaredMethods(typeof(NameGenerator)).Where(m => m.Name == "GenerateName" && !m.ContainsGenericParameters))
   .Concat(AccessTools.GetDeclaredMethods(typeof(PawnBioAndNameGenerator)).Where(m => m.Name == "GeneratePawnName"));

 static void Prefix(out bool __state) {
  __state = Session.InSimulation && UnityData.IsInMainThread;
  if (__state) Rand.PushState(Rand.Int);
 }

 static Exception? Finalizer(bool __state, Exception? __exception) {
  if (__state) Rand.PopState();
  return __exception;
 }
}

/// <summary>
/// Three answers that the game keeps for the rest of the current tick, filled by the interface as well as by the
/// simulation. A read from outside the shared simulation still answers, but what the game had kept is put back
/// exactly as it was, so the simulation of every player works only with answers it computed itself.
/// </summary>
static class OutsideSimulation {
 internal static bool Now => Session.LockstepControllingClock && !Session.InSimulation;
}

[HarmonyPatch]
static class ExitGridUiIsolation {
 static MethodBase TargetMethod() => AccessTools.PropertyGetter(AccessTools.TypeByName("Verse.ExitMapGrid"), "MapUsesExitGrid");
 static readonly FieldInfo checkedAt = AccessTools.Field(AccessTools.TypeByName("Verse.ExitMapGrid"), "lastCheckedMapTick");
 static readonly FieldInfo answer = AccessTools.Field(AccessTools.TypeByName("Verse.ExitMapGrid"), "mapUsesExitGrid");

 static void Prefix(object __instance, out (object tick, object value)? __state) =>
  __state = OutsideSimulation.Now ? (checkedAt.GetValue(__instance), answer.GetValue(__instance)) : ((object, object)?)null;

 static Exception? Finalizer(object __instance, (object tick, object value)? __state, Exception? __exception) {
  if (__state is { } kept) { checkedAt.SetValue(__instance, kept.tick); answer.SetValue(__instance, kept.value); }
  return __exception;
 }
}

[HarmonyPatch]
static class AnimalPenCacheUiIsolation {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("Verse.AnimalPenConnectedDistrictsCalculator"), "CalculateConnectedDistricts");
 static readonly FieldInfo cachedTick = AccessTools.Field(AccessTools.TypeByName("Verse.AnimalPenConnectedDistrictsCalculator"), "connectedDistrictsForRootCachedTick");
 static readonly FieldInfo cache = AccessTools.Field(AccessTools.TypeByName("Verse.AnimalPenConnectedDistrictsCalculator"), "connectedDistrictsForRootCached");

 sealed class Kept { public object Tick = 0; public readonly List<DictionaryEntry> Entries = new List<DictionaryEntry>(); }

 static void Prefix(out object? __state) {
  __state = null;
  if (!OutsideSimulation.Now) return;
  var kept = new Kept { Tick = cachedTick.GetValue(null) };
  var entries = ((IDictionary)cache.GetValue(null)).GetEnumerator();
  while (entries.MoveNext()) kept.Entries.Add(entries.Entry);
  __state = kept;
 }

 static Exception? Finalizer(object? __state, Exception? __exception) {
  if (__state is Kept kept) {
   var dictionary = (IDictionary)cache.GetValue(null);
   dictionary.Clear();
   foreach (var entry in kept.Entries) dictionary.Add(entry.Key, entry.Value);
   cachedTick.SetValue(null, kept.Tick);
  }
  return __exception;
 }
}

[HarmonyPatch]
static class SlaveRebellionCacheUiIsolation {
 static MethodBase TargetMethod() => AccessTools.Method(AccessTools.TypeByName("RimWorld.SlaveRebellionUtility"), "InitiateSlaveRebellionMtbDays");
 static readonly Type utility = AccessTools.TypeByName("RimWorld.SlaveRebellionUtility");
 static readonly FieldInfo cache = AccessTools.Field(utility, "cachedSlaveRebellionMTB");
 static readonly FieldInfo nextWipe = AccessTools.Field(utility, "pawnMtbCacheNextWipeTick");
 static readonly FieldInfo entryTick = AccessTools.Field(AccessTools.TypeByName("RimWorld.CachedRebellionMtb"), "gameTick");
 static readonly FieldInfo entryDays = AccessTools.Field(AccessTools.TypeByName("RimWorld.CachedRebellionMtb"), "mtb");

 // An entry is an object the game changes in place, so its two values are kept too.
 sealed class Kept { public object Wipe = 0; public readonly List<(object pawn, object entry, object tick, object days)> Entries = new List<(object, object, object, object)>(); }

 static void Prefix(out object? __state) {
  __state = null;
  if (!OutsideSimulation.Now) return;
  var kept = new Kept { Wipe = nextWipe.GetValue(null) };
  var entries = ((IDictionary)cache.GetValue(null)).GetEnumerator();
  while (entries.MoveNext()) kept.Entries.Add((entries.Key, entries.Value!, entryTick.GetValue(entries.Value), entryDays.GetValue(entries.Value)));
  __state = kept;
 }

 static Exception? Finalizer(object? __state, Exception? __exception) {
  if (__state is Kept kept) {
   var dictionary = (IDictionary)cache.GetValue(null);
   dictionary.Clear();
   foreach (var (pawn, entry, tick, days) in kept.Entries) { entryTick.SetValue(entry, tick); entryDays.SetValue(entry, days); dictionary.Add(pawn, entry); }
   nextWipe.SetValue(null, kept.Wipe);
  }
  return __exception;
 }
}

/// <summary>
/// A biosculpter pod keeps "can this pawn reach the ingredients" for two seconds, one pawn and cycle at a time. The interface
/// asks about its own pawn and overwrote the simulation's answer on one computer only. The two now keep separate answers.
/// The two seconds are real time, so the simulation itself asks afresh every time: a faster computer kept an old answer longer.
/// </summary>
[HarmonyPatch]
static class BiosculpterReachUiIsolation {
 static MethodBase TargetMethod() => AccessTools.Method("RimWorld.CompBiosculpterPod:CanReachRequiredIngredients");
 static readonly FieldInfo[] fields = new[] { "cacheReachIngredientsPawn", "cacheReachIngredientsCycle", "cacheReachIngredientsTime", "cacheReachIngredientsResult" }
  .Select(name => AccessTools.Field(typeof(CompBiosculpterPod), name)).ToArray();
 static readonly ConditionalWeakTable<CompBiosculpterPod, object?[]> shown = new ConditionalWeakTable<CompBiosculpterPod, object?[]>();

 static object?[] Read(CompBiosculpterPod pod) => fields.Select(f => (object?)f.GetValue(pod)).ToArray();
 static void Write(CompBiosculpterPod pod, object?[] values) { for (int i = 0; i < fields.Length; i++) fields[i].SetValue(pod, values[i]); }

 static void Prefix(CompBiosculpterPod __instance, ref bool useCache, out object?[]? __state) {
  __state = null;
  if (!OutsideSimulation.Now) {
   if (Session.LockstepControllingClock) useCache = false;
   return;
  }
  __state = Read(__instance);
  // The interface's first question starts from an empty answer.
  Write(__instance, shown.TryGetValue(__instance, out var mine) ? mine : new object?[] { null, null, float.MinValue, false });
 }

 static Exception? Finalizer(CompBiosculpterPod __instance, object?[]? __state, Exception? __exception) {
  if (__state != null) {
   shown.Remove(__instance);
   shown.Add(__instance, Read(__instance));
   Write(__instance, __state);
  }
  return __exception;
 }
}

/// <summary>
/// How many room requirements a building of the ideoligion meets is kept for the current tick, and alerts asked for it too:
/// a command of the same tick then read, on one computer only, the answer from before it.
/// </summary>
[HarmonyPatch]
static class BuildingDemandCacheUiIsolation {
 static MethodBase TargetMethod() => AccessTools.Method(typeof(IdeoBuildingPresenceDemand), "NumRequirementsMet");
 static readonly Func<IdeoBuildingPresenceDemand, Thing, int> calculate =
  AccessTools.MethodDelegate<Func<IdeoBuildingPresenceDemand, Thing, int>>(AccessTools.Method(typeof(IdeoBuildingPresenceDemand), "NumRequirementsMetCalc"));

 static bool Prefix(IdeoBuildingPresenceDemand __instance, Thing building, ref int __result) {
  if (!OutsideSimulation.Now) return true;
  __result = calculate(__instance, building);
  return false;
 }
}

/// <summary>
/// The architect's style choice without ideoligions (classic mode). Its window also dropped the remembered styles of things,
/// on the chooser's computer only and before the choice was shared. That now happens when the shared edit is applied.
/// </summary>
[HarmonyPatch]
static class ArchitectStyles {
 static MethodBase TargetMethod() => AccessTools.Method(typeof(Dialog_StyleSelection), "ClearCaches");
 static bool Prefix() => !OutsideSimulation.Now;

 internal static void Forget() {
  var ideo = Faction.OfPlayer?.ideos?.PrimaryIdeo;
  if (ideo == null) return;
  ideo.style.ResetStylesForThingDef();
  ideo.RecachePossibleBuildables();
  foreach (var category in DefDatabase<DesignationCategoryDef>.AllDefs) category.DirtyCache();
 }
}

/// <summary>
/// The style of a thing under the colony's ideoligion is remembered at the first question and saved with the game. The
/// interface asks first (icons, the bill window), without the precept that a later question of the simulation may carry, so
/// its answer is not kept.
/// </summary>
[HarmonyPatch(typeof(IdeoStyleTracker), nameof(IdeoStyleTracker.StyleForThingDef))]
static class StyleMemoryUiIsolation {
 static readonly FieldInfo field = AccessTools.Field(typeof(IdeoStyleTracker), "styleForThingDef");
 static IDictionary remembered(IdeoStyleTracker tracker) => (IDictionary)field.GetValue(tracker);

 static void Prefix(IdeoStyleTracker __instance, ThingDef thing, out bool __state) =>
  __state = OutsideSimulation.Now && thing != null && !remembered(__instance).Contains(thing);

 static Exception? Finalizer(IdeoStyleTracker __instance, ThingDef thing, bool __state, Exception? __exception) {
  if (__state) remembered(__instance).Remove(thing);
  return __exception;
 }
}

/// <summary>
/// Counting the hair, beard and tattoo frequencies of an ideoligion, the game adds the weights of repeated style tags into
/// the tag objects of the loaded defs themselves. The defs live as long as the process, so the answer depended on how many
/// times each player's game had counted before: a player who made the world and one who only loaded it got different styles.
/// The defs are put back after every count.
/// </summary>
[HarmonyPatch(typeof(IdeoStyleTracker), nameof(IdeoStyleTracker.RecalculateAvailableStyleItems))]
static class StyleTagWeightsKept {
 static readonly AccessTools.FieldRef<StyleItemTagWeighted, float> weight =
  AccessTools.FieldRefAccess<StyleItemTagWeighted, float>("baseWeight");
 static readonly AccessTools.FieldRef<StyleItemTagWeighted, float> factor =
  AccessTools.FieldRefAccess<StyleItemTagWeighted, float>("weightFactor");

 static void Prefix(IdeoStyleTracker __instance, out List<(StyleItemTagWeighted tag, float weight, float factor)> __state) {
  __state = new List<(StyleItemTagWeighted, float, float)>();
  var ideo = __instance.ideo;
  Remember(ideo.culture?.styleItemTags, __state);
  foreach (var meme in ideo.memes) Remember(meme.styleItemTags, __state);
 }

 static void Remember(List<StyleItemTagWeighted>? tags, List<(StyleItemTagWeighted, float, float)> state) {
  if (tags == null) return;
  foreach (var tag in tags) state.Add((tag, weight(tag), factor(tag)));
 }

 static Exception? Finalizer(List<(StyleItemTagWeighted tag, float weight, float factor)>? __state, Exception? __exception) {
  // Backwards, so that the first value remembered for a tag is the one that stays.
  for (var i = (__state?.Count ?? 0) - 1; i >= 0; i--) {
   weight(__state![i].tag) = __state[i].weight;
   factor(__state[i].tag) = __state[i].factor;
  }
  return __exception;
 }
}

/// <summary>
/// The role change ritual keeps the number of spectators it needs in the ritual's own data, and only the window that starts
/// it computes that number: on the computer of the player who opened the window. The outcome of the ritual depends on it, so
/// the role could change for one player and not for another. The window now works with a copy, and every player computes the
/// shared number from the same participants when the ritual begins.
/// </summary>
[HarmonyPatch]
static class RoleChangeWindowData {
 static readonly ConditionalWeakTable<RitualOutcomeComp_Data, RitualOutcomeComp_DataRoleChangeParticipants> copies =
  new ConditionalWeakTable<RitualOutcomeComp_Data, RitualOutcomeComp_DataRoleChangeParticipants>();
 static MethodBase TargetMethod() => AccessTools.Method(typeof(RitualOutcomeEffectWorker), nameof(RitualOutcomeEffectWorker.DataForComp));

 static void Postfix(ref RitualOutcomeComp_Data __result) {
  if (OutsideSimulation.Now && __result is RitualOutcomeComp_DataRoleChangeParticipants shared)
   __result = copies.GetValue(shared, _ => new RitualOutcomeComp_DataRoleChangeParticipants());
 }
}

[HarmonyPatch]
static class RoleChangeSharedData {
 static MethodBase TargetMethod() => AccessTools.GetDeclaredConstructors(typeof(LordJob_Ritual)).Single(c => c.GetParameters().Length > 0);

 static void Postfix(LordJob_Ritual __instance) {
  var effect = __instance.Ritual?.outcomeEffect;
  if (!Session.InSimulation || effect?.def.comps == null) return;
  foreach (var comp in effect.def.comps)
   if (comp is RitualOutcomeComp_RoleChangeParticipants) comp.Notify_AssignmentsChanged(__instance.assignments, effect.DataForComp(comp));
 }
}

/// <summary>
/// The developer's "Edit mode" and debug buttons of the ideoligion tab write straight into the shared ideoligion, so only the
/// player who pressed them got the change. In a shared game they are off, except in the reform window, which edits a copy
/// that is sent to everyone.
/// </summary>
internal static class IdeoDevTools {
 internal static bool Off => Session.LockstepControllingClock && !Session.InSimulation && Current.ProgramState == ProgramState.Playing && !Find.WindowStack.IsOpen<Dialog_ReformIdeo>();
}

// The check box is cleared where the details are drawn: a patch of the short DevEditMode getter could be inlined away.
[HarmonyPatch(typeof(IdeoUIUtility), nameof(IdeoUIUtility.DoIdeoDetails))]
static class IdeoDevEditModePatch {
 static void Prefix() { if (IdeoDevTools.Off) IdeoUIUtility.devEditMode = false; }
}

[HarmonyPatch(typeof(IdeoUIUtility), "DoDebugButtons")]
static class IdeoDebugButtonsPatch {
 static bool Prefix() => !IdeoDevTools.Off;
}
}
