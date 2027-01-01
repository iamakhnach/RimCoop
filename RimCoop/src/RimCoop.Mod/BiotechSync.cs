using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// What dissolving toxic waste does to relations, quests and world pollution is collected during a tick and applied once a
/// screen frame. Frames fall on other ticks on every computer: in co-op it is applied inside the shared tick.
/// </summary>
[HarmonyPatch(typeof(World), nameof(World.WorldTick))]
static class DissolutionTickPatch {
 internal static bool Applying;
 static void Postfix() {
  if (!Session.InSimulation || !ModsConfig.BiotechActive) return;
  Applying = true;
  try {
   try { CompDissolutionEffect_Goodwill.WorldUpdate(); } catch (Exception e) { Log.Error("[RimCoop] " + e); }
   try { CompDissolutionEffect_Pollution.WorldUpdate(); } catch (Exception e) { Log.Error("[RimCoop] " + e); }
  } finally { Applying = false; }
 }
}

[HarmonyPatch]
static class DissolutionFramePatch {
 static IEnumerable<System.Reflection.MethodBase> TargetMethods() {
  yield return AccessTools.Method(typeof(CompDissolutionEffect_Goodwill), nameof(CompDissolutionEffect_Goodwill.WorldUpdate));
  yield return AccessTools.Method(typeof(CompDissolutionEffect_Pollution), nameof(CompDissolutionEffect_Pollution.WorldUpdate));
 }
 static bool Prefix() => DissolutionTickPatch.Applying || !Session.LockstepControllingClock;
}

/// <summary>Events left over from the previous game do not reach the loaded one.</summary>
[HarmonyPatch(typeof(World), nameof(World.FinalizeInit))]
static class DissolutionLoadPatch {
 static void Prefix() {
  (AccessTools.Field(typeof(CompDissolutionEffect_Goodwill), "pendingGoodwillEvents").GetValue(null) as System.Collections.IList)?.Clear();
  (AccessTools.Field(typeof(CompDissolutionEffect_Pollution), "pendingWorldEvents").GetValue(null) as System.Collections.IList)?.Clear();
 }
}

/// <summary>The growth moment letter rolls the passions and traits on offer when a player first opens it. The choices are the
/// colony's: they are rolled with the letter, inside the shared simulation.</summary>
[HarmonyPatch(typeof(ChoiceLetter_GrowthMoment), nameof(ChoiceLetter_GrowthMoment.ConfigureGrowthLetter))]
static class GrowthMomentChoicesPatch {
 static readonly System.Reflection.MethodInfo roll = AccessTools.Method(typeof(ChoiceLetter_GrowthMoment), "TrySetChoices");
 static void Postfix(ChoiceLetter_GrowthMoment __instance) { if (Session.InSimulation) roll.Invoke(__instance, null); }
}

/// <summary>A letter about to run out opens by itself, unless a window that pauses the game is open. Every player has other
/// windows: inside the shared simulation the letter opens whatever is on this screen.</summary>
[HarmonyPatch(typeof(LetterStack), nameof(LetterStack.OpenAutomaticLetters))]
static class AutomaticLettersPatch {
 static bool Prefix(LetterStack __instance) {
  if (!Session.InSimulation) return true;
  foreach (var letter in __instance.LettersListForReading.ToList())
   if (letter.CanShowInLetterStack && letter.ShouldAutomaticallyOpenLetter) letter.OpenLetter();
  return false;
 }
}

/// <summary>A couple's approach to pregnancy (social tab). Looking at it writes the default for a new couple: outside the
/// simulation the tab only reads.</summary>
[HarmonyPatch(typeof(Pawn_RelationsTracker), nameof(Pawn_RelationsTracker.GetPregnancyApproachForPartner))]
static class PregnancyApproachReadPatch {
 static readonly AccessTools.FieldRef<Pawn_RelationsTracker, Dictionary<Pawn, PregnancyApproach>> approaches = AccessTools.FieldRefAccess<Pawn_RelationsTracker, Dictionary<Pawn, PregnancyApproach>>("pregnancyApproaches");
 static readonly AccessTools.FieldRef<Pawn_RelationsTracker, Pawn> owner = AccessTools.FieldRefAccess<Pawn_RelationsTracker, Pawn>("pawn");
 static bool Prefix(Pawn_RelationsTracker __instance, Pawn partner, ref PregnancyApproach __result) {
  if (!SharedCalls.Capturing) return true;
  if (!approaches(__instance).TryGetValue(partner, out __result) && !approaches(partner.relations).TryGetValue(owner(__instance), out __result)) __result = PregnancyApproach.Normal;
  return false;
 }
}

/// <summary>Which immobile mother a carrier takes a baby to is remembered in the process, and the order menu of one player
/// fills it too. What a menu finds is forgotten again.</summary>
[HarmonyPatch(typeof(ChildcareUtility), nameof(ChildcareUtility.ImmobileBreastfeederAvailable))]
static class ImmobileMotherCachePatch {
 static readonly AccessTools.FieldRef<Dictionary<Pawn, Dictionary<Pawn, Pawn>>> cache = AccessTools.StaticFieldRefAccess<Dictionary<Pawn, Dictionary<Pawn, Pawn>>>(AccessTools.Field(typeof(ChildcareUtility), "cachedHaulerBabyMotherImmobile"));
 static void Prefix(out Dictionary<Pawn, Dictionary<Pawn, Pawn>>? __state) {
  __state = null;
  if (!SharedCalls.Capturing) return;
  __state = cache();
  cache() = new Dictionary<Pawn, Dictionary<Pawn, Pawn>>();
 }
 static void Finalizer(Dictionary<Pawn, Dictionary<Pawn, Pawn>>? __state) { if (__state != null) cache() = __state; }
}

/// <summary>Colonists in labor were remembered per tick without the map: whoever asked first, a player's window or the
/// simulation, on whichever map, decided for everyone in that tick.</summary>
[HarmonyPatch(typeof(RitualObligationTargetWorker_ChildBirth), "ColonistsInLabor")]
static class ColonistsInLaborPatch {
 static bool Prefix(Map map, ref IEnumerable<Pawn> __result) {
  __result = map.mapPawns.FreeColonistsAndPrisoners.Where(p => p.health.hediffSet.HasHediff(HediffDefOf.PregnancyLabor)).ToList();
  return false;
 }
}

/// <summary>Adopting sends one letter a screen frame; two commands share a frame on one computer and not on another.</summary>
[HarmonyPatch(typeof(Designator_Adopt), nameof(Designator_Adopt.DesignateThing))]
static class AdoptFramePatch {
 static readonly AccessTools.FieldRef<Designator_Adopt, int> lastFrame = AccessTools.FieldRefAccess<Designator_Adopt, int>("lastDesignateFrame");
 static void Prefix(Designator_Adopt __instance) { if (Session.InSimulation) lastFrame(__instance) = -1; }
}

/// <summary>"Your mechanitor left without the mechs": its answer works on a list the next mechanitor overwrites.</summary>
[HarmonyPatch(typeof(MechanitorUtility), nameof(MechanitorUtility.Notify_PawnGotoLeftMap))]
static class MechanitorLeftPatch {
 static readonly List<Pawn> left = (List<Pawn>)AccessTools.Field(typeof(MechanitorUtility), "tmpLeftBehind").GetValue(null);
 static void Prefix(out int __state) => __state = SimBoxes.Opened;
 static void Postfix(int __state) {
  if (!Session.InSimulation || SimBoxes.Opened == __state) return;
  var mechs = left.ToList();
  SimBoxes.BeforeAnswer(() => { left.Clear(); left.AddRange(mechs.Where(m => !m.Destroyed && m.GetMechControlGroup() != null)); });
 }
}

/// <summary>
/// The xenogerm window keeps its own lists of genepacks. The game never changes the banks while it is open (it pauses),
/// except through the window's own "eject", which updates the lists on the spot. In co-op the eject runs a tick later as a
/// shared order, and another player may eject or move a genepack too: the lists follow the banks while the window is drawn,
/// or a genepack that is gone stays chosen and the assembly is cancelled as soon as it starts.
/// </summary>
[HarmonyPatch(typeof(Dialog_CreateXenogerm), "DrawGenes")]
static class XenogermWindowListsPatch {
 static readonly AccessTools.FieldRef<Dialog_CreateXenogerm, Building_GeneAssembler> assembler = AccessTools.FieldRefAccess<Dialog_CreateXenogerm, Building_GeneAssembler>("geneAssembler");
 static readonly AccessTools.FieldRef<Dialog_CreateXenogerm, List<Genepack>> library = AccessTools.FieldRefAccess<Dialog_CreateXenogerm, List<Genepack>>("libraryGenepacks");
 static readonly AccessTools.FieldRef<Dialog_CreateXenogerm, List<Genepack>> unpowered = AccessTools.FieldRefAccess<Dialog_CreateXenogerm, List<Genepack>>("unpoweredGenepacks");
 static readonly AccessTools.FieldRef<Dialog_CreateXenogerm, List<Genepack>> selected = AccessTools.FieldRefAccess<Dialog_CreateXenogerm, List<Genepack>>("selectedGenepacks");
 static readonly System.Reflection.MethodInfo search = AccessTools.Method(typeof(Dialog_CreateXenogerm), "UpdateSearchResults");
 static readonly System.Reflection.MethodInfo changed = AccessTools.Method(typeof(Dialog_CreateXenogerm), "OnGenesChanged");

 static void Prefix(Dialog_CreateXenogerm __instance) {
  if (!Session.LockstepControllingClock) return;
  var building = assembler(__instance);
  // GetGenepacks returns one shared list: copied at once.
  var all = building.GetGenepacks(includePowered: true, includeUnpowered: true).ToList();
  var off = building.GetGenepacks(includePowered: false, includeUnpowered: true).ToList();
  if (Same(library(__instance), all) && Same(unpowered(__instance), off)) return;
  Fill(library(__instance), all);
  Fill(unpowered(__instance), off);
  selected(__instance).RemoveAll(pack => !all.Contains(pack));
  search.Invoke(__instance, null);
  changed.Invoke(__instance, null);
 }

 static bool Same(List<Genepack> shown, List<Genepack> held) => shown.Count == held.Count && !held.Except(shown).Any();
 static void Fill(List<Genepack> shown, List<Genepack> held) { shown.Clear(); shown.AddRange(held); shown.SortGenepacks(); }
}

/// <summary>
/// A gene set gets its name from <see cref="Rand"/> the first time anything asks for it: for an extracted genepack that is
/// usually the window of one player. Every player got another name, and whoever had not looked yet drew it from the shared
/// stream when the game asked (a genepack that rots away is named in a message). The name is drawn from the genes alone.
/// </summary>
[HarmonyPatch(typeof(GeneSet), nameof(GeneSet.GenerateName))]
static class GeneSetNamePatch {
 static void Prefix(GeneSet __instance, out bool __state) {
  __state = Session.LockstepControllingClock && UnityData.IsInMainThread;
  if (__state) Rand.PushState(__instance.GenesListForReading.Aggregate(0, (seed, gene) => Gen.HashCombineInt(seed, GenText.StableStringHash(gene.defName))));
 }

 static Exception? Finalizer(bool __state, Exception? __exception) {
  if (__state) Rand.PopState();
  return __exception;
 }
}
}
