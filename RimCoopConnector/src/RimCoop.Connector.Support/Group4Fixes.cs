using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;
using RimWorld;
using Verse;

namespace RimCoop {
/// <summary>Both ways into a game. Mods that leave changes behind in one game are put back here.</summary>
internal static class GameStarts {
 internal static IEnumerable<MethodBase> Methods() => new[] { AccessTools.Method(typeof(Game), nameof(Game.LoadGame)), AccessTools.Method(typeof(Game), nameof(Game.InitNewGame)) };
}

// ---- Vanilla Factions Expanded, Classical: perks ------------------------------------------
// A perk installs its Harmony patches when taken and nothing removes them on loading another game, and the
// patches do not ask whether the perk is still active. A player who had another save open kept them.

[ForMod("OskarPotocki.VFE.Classical")]
[HarmonyPatch]
static class ClassicalPerkPatchesReset {
 static bool Prepare() => AccessTools.TypeByName("VFEC.Perks.PerkWorker") != null;
 static IEnumerable<MethodBase> TargetMethods() => GameStarts.Methods();

 static void Prefix() {
  try {
   var worker = AccessTools.TypeByName("VFEC.Perks.PerkWorker");
   var applied = AccessTools.Field(worker, "APPLIED").GetValue(null);
   var harm = AccessTools.Field(AccessTools.TypeByName("VFEC.ClassicMod"), "Harm").GetValue(null);
   foreach (var patch in ((IEnumerable)applied).Cast<object>().ToList())
    AccessTools.Method(patch.GetType(), "Unapply").Invoke(patch, new[] { harm });
   applied.GetType().GetMethod("Clear")!.Invoke(applied, null);
   // How many active perks touch each stat: counted again as the save's perks are added back.
   var stats = (byte[])AccessTools.Field(worker, "cachedStatsToModify").GetValue(null);
   Array.Clear(stats, 0, stats.Length);
  } catch (Exception e) { PatchSafety.Report(e, MethodBase.GetCurrentMethod()); }
 }
}

// ---- More Faction Interaction: rewards that rewrite definitions ---------------------------
// The expo's rewards and the trader fee change Defs, which stay changed until the program is restarted:
// a player who had loaded before (or already played) had other numbers than one who just started.

[ForMod("Mlie.MoreFactionInteraction")]
[HarmonyPatch]
static class MoreFactionInteractionDefsReset {
 static List<Action>? restore;
 static IEnumerable<MethodBase> TargetMethods() => GameStarts.Methods();

 static void Prefix() {
  try {
   // The first call is before the first game of the launch: the definitions are still the loaded ones.
   if (restore == null) restore = Snapshot();
   else foreach (var step in restore) step();
  } catch (Exception e) { PatchSafety.Report(e, MethodBase.GetCurrentMethod()); }
 }

 static List<Action> Snapshot() {
  var steps = new List<Action>();
  var spawner = DefDatabase<ThingDef>.GetNamedSilentFail("InfiniteChemreactor")?.comps.OfType<CompProperties_Spawner>().FirstOrDefault();
  if (spawner != null) { var range = spawner.spawnIntervalRange; steps.Add(() => spawner.spawnIntervalRange = range); }
  var pemmican = DefDatabase<ThingDef>.GetNamedSilentFail("Pemmican");
  if (pemmican != null) {
   var comps = pemmican.comps.ToList();
   steps.Add(() => { pemmican.comps.Clear(); pemmican.comps.AddRange(comps); });
  }
  var tea = DefDatabase<ThingDef>.GetNamedSilentFail("PsychiteTea")?.ingestible?.outcomeDoers?.OfType<IngestionOutcomeDoer_GiveHediff>().FirstOrDefault();
  if (tea != null) { var severity = tea.severity; steps.Add(() => tea.severity = severity); }
  foreach (var trader in DefDatabase<TraderKindDef>.AllDefsListForReading.Where(d => d.defName.StartsWith("MFI_EmptyTrader_"))) {
   var kind = trader;
   var label = kind.label;
   steps.Add(() => kind.label = label);
   foreach (var generator in kind.stockGenerators.Where(g => g.HandlesThingDef(ThingDefOf.Silver))) {
    var stock = generator;
    var count = stock.countRange;
    steps.Add(() => stock.countRange = count);
   }
  }
  return steps;
 }
}

// ---- Vanilla Social Interactions Expanded: a new trait ------------------------------------
// Looking for a trait the mod removed the unfit ones from the game's own list of traits, for good: every
// pawn generated afterwards on that computer chose from the shorter list.

[ForMod("VanillaExpanded.VanillaSocialInteractionsExpanded")]
[HarmonyPatch]
static class SocialInteractionsTraitList {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VanillaSocialInteractionsExpanded.SocialInteractionsManager", "TryDevelopNewTrait");
 static void Prefix(out List<TraitDef> __state) => __state = DefDatabase<TraitDef>.AllDefsListForReading.ToList();

 static Exception? Finalizer(List<TraitDef> __state, Exception? __exception) {
  if (__state != null) {
   var all = DefDatabase<TraitDef>.AllDefsListForReading;
   all.Clear();
   all.AddRange(__state);
  }
  return __exception;
 }
}

// ---- Alpha Biomes: the magma and tar sprayers ---------------------------------------------
// Their puffs take random numbers only while this computer has room for more motes.

[ForMod("sarg.alphabiomes")]
[HarmonyPatch]
static class AlphaBiomesSprayerRand {
 static IEnumerable<MethodBase> TargetMethods() =>
  ModFixes.DeclaredMethods("AlphaBiomes.MagmaSprayer", "ThrowAirPuffUp").Concat(ModFixes.DeclaredMethods("AlphaBiomes.TarSprayer", "ThrowAirPuffUp"));

 static void Prefix(out bool __state) { __state = Session.LockstepControllingClock; if (__state) Rand.PushState(); }
 static void Postfix(ref bool __state) { if (!__state) return; Rand.PopState(); __state = false; }
 static Exception? Finalizer(ref bool __state, Exception? __exception, MethodBase __originalMethod) {
  if (__state) Rand.PopState();
  if (__exception != null) PatchSafety.Report(__exception, __originalMethod);
  return __exception;
 }
}

// ---- Vanilla Furniture Expanded, Props and Decor: the price --------------------------------
// The price of a prop is nothing for a player in developer mode, so the silver taken differed.

[ForMod(ModMapFixes.PropsAndDecor)]
[HarmonyPatch]
static class PropsPriceWithoutDevMode {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VFEProps.Utils", "CostCalculator");
 static bool DevModeHere() => !Session.LockstepControllingClock && Prefs.DevMode;

 static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions) {
  var devMode = AccessTools.PropertyGetter(typeof(Prefs), nameof(Prefs.DevMode));
  foreach (var i in instructions) {
   if (i.Calls(devMode)) i.operand = AccessTools.Method(typeof(PropsPriceWithoutDevMode), nameof(DevModeHere));
   yield return i;
  }
 }
}

// ---- Vanilla Aspirations Expanded ----------------------------------------------------------
// The aspirations offered at a birthday were rolled when a player opened the letter.

[ForMod("VanillaExpanded.VanillaAspirationsExpanded")]
[HarmonyPatch]
static class AspirationChoicesRolledInGame {
 static IEnumerable<MethodBase> TargetMethods() => ModFixes.DeclaredMethods("VAspirE.ChoiceLetter_GrowthMoment_Aspirations", "ConfigureChoiceLetterAspirations");

 static void Postfix(object __instance) {
  if (!Session.InSimulation) return;
  try { AccessTools.Method(__instance.GetType(), "TrySetAspirationChoices").Invoke(__instance, null); }
  catch (Exception e) { PatchSafety.Report(e, MethodBase.GetCurrentMethod()); }
 }
}

/// <summary>Whether a pawn has the need was read from a list each computer refreshes at its own moments, and
/// completing aspirations depends on it.</summary>
[ForMod("VanillaExpanded.VanillaAspirationsExpanded")]
[HarmonyPatch]
static class AspirationNeedFromPawn {
 static readonly AccessTools.FieldRef<Need, Pawn> pawnOf = AccessTools.FieldRefAccess<Need, Pawn>("pawn");
 static MethodBase? Target => AccessTools.TypeByName("VAspirE.Need_Fulfillment") is Type type ? AccessTools.DeclaredPropertyGetter(type, "ShowOnNeedList") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;

 static bool Prefix(Need __instance, ref bool __result) {
  if (!Session.LockstepControllingClock) return true;
  var pawn = pawnOf(__instance);
  var android = DefDatabase<GeneDef>.GetNamedSilentFail("VREA_Power");
  __result = !pawn.Dead && (pawn.IsFreeColonist || pawn.IsPrisonerOfColony) && (android == null || pawn.genes?.HasActiveGene(android) == false);
  return false;
 }
}

// ---- InterRim Ballistic Missile ------------------------------------------------------------

/// <summary>The "missile incoming" alert pauses the game while it is drawn. On a guest that stopped only the
/// guest's clock, until the host next changed the speed: only the host's alert pauses, and everyone follows.</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmIncomingPausePatch {
 static MethodBase? Target => AccessTools.TypeByName("IRBM.Alert_MissileIncoming") is Type type ? AccessTools.DeclaredPropertyGetter(type, "IncomingMissiles") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Prefix(out TimeSpeed __state) => __state = Find.TickManager.CurTimeSpeed;
 static void Postfix(TimeSpeed __state) {
  if (Session.LockstepIsGuest) Find.TickManager.CurTimeSpeed = __state;
 }
}

/// <summary>Whether a missile is coming at the colony is worked out on first asking and then kept and saved. The
/// alert asked first on one computer and the silos' air defence on another, possibly with a different answer:
/// it is worked out as the missile appears, the same tick everywhere.</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmIncomingDecidedAtLaunch {
 static MethodBase? Target => AccessTools.TypeByName("IRBM.WorldObject_Missile") is Type type ? AccessTools.DeclaredMethod(type, "PostAdd") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static void Postfix(object __instance) {
  if (!Session.LockstepControllingClock) return;
  try {
   var comp = AccessTools.Property(__instance.GetType(), "MissileComp").GetValue(__instance, null);
   if (comp != null) AccessTools.Property(comp.GetType(), "IsIncoming").GetValue(comp, null);
  } catch (Exception e) { PatchSafety.Report(e, MethodBase.GetCurrentMethod()); }
 }
}

/// <summary>How often the mod's factions think about striking depends on whether battle music plays. That is
/// asked of the music player; inside the simulation the answer is taken from the maps' danger alone.</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmDangerFromMaps {
 static MethodBase? Target => AccessTools.PropertyGetter(typeof(MusicManagerPlay), "DangerMusicMode");
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(ref bool __result) {
  if (!Session.InSimulation) return true;
  __result = false;
  foreach (var map in Find.Maps) if (map.dangerWatcher.DangerRating == StoryDanger.High) __result = true;
  return false;
 }
}

/// <summary>The thought of the uncertainty trait gives the pawn its hediff when first evaluated, and thoughts are
/// also evaluated by the needs tab of whoever looks: only the simulation gives it.</summary>
[ForMod(IrbmSupport.PackageId)]
[HarmonyPatch]
static class IrbmUncertaintyHediffInSimulation {
 static MethodBase? Target => AccessTools.TypeByName("IRBM.ThoughtWorker_HeisenbergUncertainty") is Type type ? AccessTools.DeclaredMethod(type, "CurrentStateInternal") : null;
 static bool Prepare() => Target != null;
 static MethodBase TargetMethod() => Target!;
 static bool Prefix(Pawn __0, ref ThoughtState __result) {
  if (!Session.LockstepControllingClock || Session.InSimulation) return true;
  var trait = DefDatabase<TraitDef>.GetNamedSilentFail("IRBM_HeisenbergUncertaintyTrait");
  __result = trait != null && __0.story?.traits?.HasTrait(trait) == true;
  return false;
 }
}
}
