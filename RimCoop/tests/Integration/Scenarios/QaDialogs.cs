#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimCoop.Core;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace RimCoop {
/// <summary>
/// QA only: decisions the game would ask, created at the same tick on every peer by a test command
/// (the storyteller does not make them on demand). They are made as if the game opened them by itself.
/// </summary>
internal static class QaDialogs {
 internal const string TreeA = "QA Tree A", TreeB = "QA Tree B", LetterName = "QA Letter", ColonyName = "QA Colony", ColonyName2 = "QA Colony Two", SettlementName = "QA Settlement";
 internal static int LastQuestId = -1;
 internal static string QaAbility = "";
 internal static int QaAbilityPawn;
 internal static int QaBed, QaBedPawn;

 /// <summary>A target the ability accepts: none, the caster, or a cell next to it.</summary>
 internal static LocalTargetInfo QaAbilityTarget(Ability ability) {
  if (!ability.def.targetRequired) return ability.pawn;
  var pawn = ability.pawn;
  var candidates = new List<LocalTargetInfo>();
  foreach (var c in GenAdj.CellsAdjacent8Way(pawn)) if (c.InBounds(pawn.Map) && c.Standable(pawn.Map)) candidates.Add(c);
  foreach (var t in candidates) {
   try { if (ability.verb.ValidateTarget(t, false) && ability.CanApplyOn(t)) return t; } catch { }
  }
  return LocalTargetInfo.Invalid;
 }
 static LetterDef? letterDef;

 internal static LetterDef LetterDef {
  get {
   if (letterDef != null) return letterDef;
   letterDef = DefDatabase<LetterDef>.GetNamedSilentFail("RimCoopQaChoice");
   if (letterDef == null) {
    var like = LetterDefOf.NeutralEvent;
    letterDef = new LetterDef { defName = "RimCoopQaChoice", letterClass = typeof(QaChoiceLetter), color = like.color, flashColor = like.flashColor, flashInterval = like.flashInterval, arriveSound = like.arriveSound, icon = like.icon };
    DefDatabase<LetterDef>.Add(letterDef);
   }
   return letterDef;
  }
 }

 internal static string? Apply(Intent c) {
  // Made as the game itself would: not on behalf of the player who sent the test command.
  var scope = Session.CurrentCommandScope;
  Session.CurrentCommandScope = null;
  try {
   switch (c.Option) {
    case "tree": {
     var node = new DiaNode("RimCoop QA: a decision the game asks the colony. Choose A or B.");
     node.options.Add(new DiaOption("QA choice A") { action = () => Faction.OfPlayer.Name = TreeA, resolveTree = true });
     node.options.Add(new DiaOption("QA choice B") { action = () => Faction.OfPlayer.Name = TreeB, resolveTree = true });
     Find.WindowStack.Add(new Dialog_NodeTree(node, false, false, "RimCoop QA decision"));
     return null;
    }
    case "letter": {
     var letter = (ChoiceLetter)LetterMaker.MakeLetter("RimCoop QA letter", "A letter with a choice, sent by the QA run.", LetterDef);
     Find.LetterStack.ReceiveLetter(letter);
     return null;
    }
    case "name": Find.WindowStack.Add(new Dialog_NamePlayerFaction()); return null;
    case "name2": {
     // The game's two-part naming (colony and settlement in one window), opened as the game does on a new colony.
     var settlement = Find.WorldObjects.Settlements.Where(s => s.Faction == Faction.OfPlayer).OrderBy(s => s.ID).FirstOrDefault();
     var ctor = typeof(Dialog_NamePlayerFactionAndSettlement).GetConstructors().FirstOrDefault(k => k.GetParameters().Length == 1 && settlement != null && k.GetParameters()[0].ParameterType.IsInstanceOfType(settlement))
      ?? typeof(Dialog_NamePlayerFactionAndSettlement).GetConstructors().FirstOrDefault(k => k.GetParameters().Length == 0);
     if (ctor == null) return "No constructor of the colony and settlement naming window";
     Find.WindowStack.Add((Window)ctor.Invoke(ctor.GetParameters().Length == 0 ? new object[0] : new object[] { settlement! }));
     return null;
    }
    case "ability": {
     // A harmless ability every peer grants to the same colonist (the storyteller does not hand them out).
     var pawn = Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).FirstOrDefault();
     if (pawn?.abilities == null) return "No colonist for the QA ability";
     // Abilities of the game and its DLC only: a mod's ability (Alpha Genes' sterilizing breath) may need
     // more than a free cell next to the caster and would fail the check for reasons of its own.
     foreach (var def in DefDatabase<AbilityDef>.AllDefsListForReading.Where(d => !d.hostile && d.abilityClass == typeof(Ability) && !d.IsPsycast && d.modContentPack?.IsOfficialMod == true && (ModsConfig.IdeologyActive || !(d.comps?.Any(c => c.GetType().Name.IndexOf("Ritual", StringComparison.Ordinal) >= 0) ?? false))).OrderBy(d => d.defName)) {
      if (pawn.abilities.GetAbility(def, true) != null) continue;
      pawn.abilities.GainAbility(def);
      var ability = pawn.abilities.GetAbility(def, false);
      // A cast the caster can make alone: no target, or a nearby cell (not another pawn: bloodfeed and the like).
      var qaTarget = ability == null ? LocalTargetInfo.Invalid : QaAbilityTarget(ability);
      bool cellAbility = ability?.verb?.verbProps?.targetParams?.canTargetLocations == true;
      if (ability != null && ability.CanCast.Accepted && qaTarget.IsValid && (!def.targetRequired || !qaTarget.HasThing && cellAbility)) {
       QaAbility = def.defName; QaAbilityPawn = pawn.thingIDNumber;
       Log.Message("[RimCoop QA DECISION] ability " + def.defName + " granted to " + pawn.LabelShort + " (" + pawn.thingIDNumber + ")");
       return null;
      }
      pawn.abilities.RemoveAbility(def);
     }
     Log.Message("[RimCoop QA DECISION] ability none: the active content has no harmless ability (base game only)");
     return null;
    }
    case "bed": {
     // A wooden bed every peer builds at the same free cell next to the same colonist.
     var map = Find.AnyPlayerHomeMap;
     var pawn = map?.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).FirstOrDefault();
     if (pawn == null) return "No colonist for the QA bed";
     var def = ThingDefOf.Bed;
     foreach (var cell in GenRadial.RadialCellsAround(pawn.Position, 12f, true)) {
      if (!cell.InBounds(map) || !GenConstruct.CanPlaceBlueprintAt(def, cell, Rot4.North, map, godMode: true, stuffDef: ThingDefOf.WoodLog).Accepted) continue;
      bool clear = true;
      foreach (var occ in GenAdj.OccupiedRect(cell, Rot4.North, def.size)) if (!occ.InBounds(map) || !occ.Standable(map) || occ.GetFirstItem(map) != null || occ.GetFirstPawn(map) != null) { clear = false; break; }
      if (!clear) continue;
      var bed = (Building_Bed)ThingMaker.MakeThing(def, ThingDefOf.WoodLog);
      bed.SetFaction(Faction.OfPlayer);
      GenSpawn.Spawn(bed, cell, map, Rot4.North);
      QaBed = bed.thingIDNumber; QaBedPawn = pawn.thingIDNumber;
      Log.Message("[RimCoop QA DECISION] bed " + bed.thingIDNumber + " at " + cell + " for " + pawn.LabelShort);
      return null;
     }
     return "No room for the QA bed";
    }
    case "quest": {
     var home = Find.AnyPlayerHomeMap;
     if (home != null) Log.Message("[RimCoop QA WEALTH] tick=" + Find.TickManager.TicksGame + " total=" + home.wealthWatcher.WealthTotal.ToString("R") + " items=" + home.wealthWatcher.WealthItems.ToString("R") + " buildings=" + home.wealthWatcher.WealthBuildings.ToString("R") + " pawns=" + home.wealthWatcher.WealthPawns.ToString("R") + " points=" + StorytellerUtility.DefaultThreatPointsNow(home).ToString("R"));
     var names = new[] { "OpportunitySite_ItemStash", "OpportunitySite_PeaceTalks", "TradeRequest", "Hospitality_Refugee", "OpportunitySite_DownedRefugee" };
     foreach (var def in names.Select(n => DefDatabase<QuestScriptDef>.GetNamedSilentFail(n)).Where(d => d != null)
      .Concat(DefDatabase<QuestScriptDef>.AllDefsListForReading.Where(d => d.IsRootAny && d.defName.StartsWith("OpportunitySite", StringComparison.Ordinal)).OrderBy(d => d.defName))) {
      try {
       if (!def!.CanRun(400f, Find.World)) continue;
       var quest = QuestUtility.GenerateQuestAndMakeAvailable(def, 400f);
       if (quest == null || quest.State != QuestState.NotYetAccepted) continue;
       LastQuestId = quest.id;
       LogRewards(quest);
       Log.Message("[RimCoop QA DECISION] quest " + def.defName + " id=" + quest.id);
       return null;
      } catch (Exception e) { Log.Message("[RimCoop QA DECISION] quest " + def!.defName + " failed: " + e.Message); }
     }
     return "No QA quest could be generated";
    }
    default:
     if (c.Option.StartsWith("gravqa:", StringComparison.Ordinal)) return QaGravship.Apply(c);
     if (c.Option.StartsWith("feat:", StringComparison.Ordinal)) return QaFeatures.Command(c.Option.Substring(5), scope);
     if (c.Option.StartsWith("fstate:", StringComparison.Ordinal)) return QaFeatures.State(c.Option.Substring(7));
     if (c.Option.StartsWith("scen:", StringComparison.Ordinal)) return QaScenarios.Command(c.Option.Substring(5));
     return "Unknown QA dialog";
   }
  } finally { Session.CurrentCommandScope = scope; }
 }

 /// <summary>Every reward of the quest with its market value (the peers must agree on all of them).</summary>
 static void LogRewards(Quest quest) {
  foreach (var choice in quest.PartsListForReading.OfType<QuestPart_Choice>())
   for (int i = 0; i < choice.choices.Count; i++)
    foreach (var reward in choice.choices[i].rewards) {
     string items = reward is Reward_Items ri ? string.Join(", ", ri.items.Select(t => t.def.defName + (t.Stuff != null ? "/" + t.Stuff.defName : "") + "x" + t.stackCount + " q=" + (t.TryGetQuality(out var q) ? q.ToString() : "-") + " hp=" + t.HitPoints + " mv=" + t.MarketValue.ToString("R"))) : "";
     Log.Message("[RimCoop QA REWARD] quest=" + quest.id + " choice=" + i + " " + reward.GetType().Name + " value=" + reward.TotalMarketValue.ToString("R") + " " + items);
    }
 }

 /// <summary>Saves this game's screen next to its log (host-…png / guest-…png).</summary>
 internal static void Shot(string name, bool prefix = true) {
  try {
   var args = Environment.GetCommandLineArgs();
   int i = Array.IndexOf(args, "-logFile");
   // The 1.7 wrapper keeps -logFile to itself, so the run folder also comes with -rimcoopqashot=<file in it>.
   string log = i >= 0 && i + 1 < args.Length ? args[i + 1] : GenCommandLine.TryGetCommandLineArg("rimcoopqashot", out var shot) ? shot : "";
   if (log.Length == 0) return;
   string dir = Path.GetDirectoryName(log) ?? "";
   if (dir.Length == 0) return;
   string path = Path.Combine(dir, (prefix ? (Session.Hosting ? "host-" : "guest-") : "") + name + ".png");
   ScreenCapture.CaptureScreenshot(path);
   Log.Message("[RimCoop QA SHOT] " + path);
  } catch (Exception e) { Log.Message("[RimCoop QA SHOT] failed: " + e.Message); }
 }
}

/// <summary>QA letter with a choice: "QA accept" renames the colony and removes the letter.</summary>
public class QaChoiceLetter : ChoiceLetter {
 public override IEnumerable<DiaOption> Choices {
  get {
   yield return new DiaOption("QA accept") { action = () => { Faction.OfPlayer.Name = QaDialogs.LetterName; Find.LetterStack.RemoveLetter(this); }, resolveTree = true };
   yield return Option_Close;
  }
 }
}


/// <summary>QA: every thing reward the generator makes, with the value it counted (host and guest must agree).</summary>
[HarmonyPatch(typeof(RewardsGenerator), "GenerateThingReward")]
static class QaRewardTrace {
 static void Postfix(float rewardValue, ref float valueActuallyUsed, Reward __result) {
  if (!Session.LockstepControllingClock) return;
  string items = __result is Reward_Items ri ? string.Join(", ", ri.items.Select(t => t.def.defName + (t.Stuff != null ? "/" + t.Stuff.defName : "") + "x" + t.stackCount + " q=" + (t.TryGetQuality(out var q) ? q.ToString() : "-") + " mv=" + t.MarketValue.ToString("R"))) : __result?.GetType().Name ?? "null";
  Log.Message("[RimCoop QA REWARDGEN] tick=" + Find.TickManager.TicksGame + " want=" + rewardValue.ToString("R") + " used=" + valueActuallyUsed.ToString("R") + " " + items);
 }
}


/// <summary>QA: the options a random-option item maker chooses from, with availability and weight.</summary>
[HarmonyPatch(typeof(ThingSetMaker_RandomOption), "Generate", new[] { typeof(ThingSetMakerParams), typeof(List<Thing>) })]
static class QaRandomOptionTrace {
 static readonly System.Reflection.MethodInfo weight = AccessTools.Method(typeof(ThingSetMaker_RandomOption), "GetSelectionWeight");
 static void Prefix(ThingSetMaker_RandomOption __instance, ThingSetMakerParams parms) {
  if (!Session.LockstepControllingClock || !Session.InSimulation) return;
  var parts = new List<string>();
  Rand.PushState(12345);
  try {
   foreach (var o in __instance.options) {
    bool can = false; float w = -1f;
    try { can = o.thingSetMaker.CanGenerate(parms); w = (float)weight.Invoke(__instance, new object[] { o, parms }); } catch (Exception e) { parts.Add("error " + e.GetType().Name); }
    string what = o.thingSetMaker.GetType().Name + (o.thingSetMaker.fixedParams.filter?.AnyAllowedDef?.defName is string d ? ":" + d : "");
    parts.Add(what + (can ? "" : " (no)") + " w=" + w.ToString("R"));
   }
  } finally { Rand.PopState(); }
  Log.Message("[RimCoop QA RANDOMOPTION] tick=" + Find.TickManager.TicksGame + " " + string.Join(" | ", parts));
 }
}

static partial class LockstepCommandProbe {
 // ---- decisions and dialogs (NativeDecisions.cs, NativeDialogs.cs) ----
 static readonly System.Reflection.MethodInfo activate = AccessTools.Method(typeof(DiaOption), "Activate");
 static readonly System.Reflection.MethodInfo named = AccessTools.Method(typeof(Dialog_GiveName), "Named");
 static readonly System.Reflection.MethodInfo namedSecond = AccessTools.Method(typeof(Dialog_GiveName), "NamedSecond");
 static Decisions.Pending? qaName2;
 static Settlement? QaSettlement => Find.WorldObjects.Settlements.Where(s => s.Faction == Faction.OfPlayer).OrderBy(s => s.ID).FirstOrDefault();
 static Decisions.Pending? qaTree, qaName;
 static Letter? qaLetter;
 static Quest? qaQuest;
 static Ability? qaAbility;
 static Pawn? qaCaravanPawn, qaJobPawn;
 static IntVec3 qaJobCell;

 static Decisions.Pending? FindPending(string prefix, string labelPart) =>
  Decisions.PendingList.FirstOrDefault(p => p.Key.StartsWith(prefix, StringComparison.Ordinal) && p.Label.IndexOf(labelPart, StringComparison.OrdinalIgnoreCase) >= 0);

 static void Choose(Dialog_NodeTree tree, int index) {
  var options = DialogSync.curNode(tree)?.options;
  if (options == null || index >= options.Count) { Log.Message("[RimCoop QA CMD] no option " + index); return; }
  activate.Invoke(options[index], null);
 }

 /// <summary>Guest stages 40…49. Returns true when finished.</summary>
 static int nameBothStep;

 /// <summary>The two-part naming (colony and settlement) between the colony naming and the quest steps.</summary>
 static void NameBothStep(float now) {
  stageAt = now;
  switch (nameBothStep++) {
   case 1:
    qaName2 = FindPending("name:", "colony and settlement");
    Log.Message("[RimCoop QA CMD] two-part naming pending=" + qaName2?.Key);
    if (qaName2 != null) Decisions.Open(qaName2);
    break;
   case 2:
    if (qaName2?.Window is Dialog_GiveName both && Find.WindowStack.IsOpen(both)) {
     QaDialogs.Shot("4-name-both");
     // What the dialog's OK button does with two valid names: Named, then NamedSecond.
     named.Invoke(both, new object[] { QaDialogs.ColonyName2 });
     namedSecond.Invoke(both, new object[] { QaDialogs.SettlementName });
     both.Close();
    } else Log.Message("[RimCoop QA CMD] the two-part naming window did not open");
    break;
   default: {
    var settlement = QaSettlement;
    bool gone = !Decisions.PendingList.Any(p => p.Key.StartsWith("name:", StringComparison.Ordinal));
    Check("dialog-name-both", qaName2 != null && Faction.OfPlayer.Name == QaDialogs.ColonyName2 && settlement?.Name == QaDialogs.SettlementName && gone,
     "faction='" + Faction.OfPlayer.Name + "' settlement='" + settlement?.Name + "' pendingNamingLeft=" + string.Join(",", Decisions.PendingList.Where(p => p.Key.StartsWith("name:", StringComparison.Ordinal)).Select(p => p.Key)));
    DialogSync.SubmitQa("quest");
    nameBothStep = 0;
    break;
   }
  }
 }

 static bool DialogStages(float now) {
  if (now - stageAt < 1.2f) return false;
  if (nameBothStep > 0) { NameBothStep(now); return false; }
  switch (stage) {
   case 40:
    DialogSync.SubmitQa("tree"); DialogSync.SubmitQa("letter"); DialogSync.SubmitQa("name");
    Log.Message("[RimCoop QA CMD] asked for a QA decision, letter and naming at tick " + Find.TickManager.TicksGame);
    break;
   case 41: {
    qaTree = FindPending("sim:", "RimCoop QA");
    qaName = FindPending("name:", "colony");
    qaLetter = Find.LetterStack.LettersListForReading.OfType<QaChoiceLetter>().LastOrDefault();
    bool notOpened = qaTree != null && !Find.WindowStack.IsOpen(qaTree.Window);
    Check("dialog-pending", qaTree != null && qaName != null && qaLetter != null && notOpened,
     "tree=" + qaTree?.Key + " name=" + qaName?.Key + " letter=" + qaLetter?.ID + " notOpenedByItself=" + notOpened + " panel=" + Find.WindowStack.IsOpen<CoopDecisionsWindow>());
    QaDialogs.Shot("1-panel");
    if (qaTree != null) Decisions.Open(qaTree);
    break;
   }
   case 42:
    Check("dialog-open", qaTree != null && Find.WindowStack.IsOpen(qaTree.Window), "open=" + (qaTree != null && Find.WindowStack.IsOpen(qaTree.Window)));
    QaDialogs.Shot("2-dialog");
    if (qaTree?.Window is Dialog_NodeTree decision) Choose(decision, 0);
    break;
   case 43: {
    bool gone = qaTree != null && !Decisions.IsPending(qaTree.Key) && !Find.WindowStack.IsOpen(qaTree.Window);
    Check("dialog-tree-choice", Faction.OfPlayer.Name == QaDialogs.TreeA && gone, "faction='" + Faction.OfPlayer.Name + "' resolved=" + gone);
    if (qaLetter != null) qaLetter.OpenLetter();
    break;
   }
   case 44: {
    var letterWindow = Find.WindowStack.Windows.OfType<Dialog_NodeTree>().LastOrDefault();
    QaDialogs.Shot("3-letter");
    if (letterWindow != null) Choose(letterWindow, 0); else Log.Message("[RimCoop QA CMD] the letter did not open");
    break;
   }
   case 45: {
    bool removed = qaLetter != null && !Find.LetterStack.LettersListForReading.Contains(qaLetter);
    Check("dialog-letter-choice", Faction.OfPlayer.Name == QaDialogs.LetterName && removed, "faction='" + Faction.OfPlayer.Name + "' letterRemoved=" + removed);
    if (qaName != null) Decisions.Open(qaName);
    break;
   }
   case 46:
    if (qaName?.Window is Dialog_GiveName give && Find.WindowStack.IsOpen(give)) {
     QaDialogs.Shot("4-name");
     // What the dialog's OK button does with a valid name.
     named.Invoke(give, new object[] { QaDialogs.ColonyName });
     give.Close();
    } else Log.Message("[RimCoop QA CMD] the naming window did not open");
    break;
   case 47: {
    bool gone = qaName != null && !Decisions.IsPending(qaName.Key);
    Check("dialog-name", Faction.OfPlayer.Name == QaDialogs.ColonyName && gone, "faction='" + Faction.OfPlayer.Name + "' resolved=" + gone);
    // Two-part naming next (colony and settlement in one window), then the quest steps.
    DialogSync.SubmitQa("name2");
    nameBothStep = 1;
    break;
   }
   case 48:
    qaQuest = Find.QuestManager.QuestsListForReading.FirstOrDefault(q => q.id == QaDialogs.LastQuestId);
    if (qaQuest != null) qaQuest.Accept(null); // the quests tab's Accept button
    else Log.Message("[RimCoop QA CMD] no QA quest was generated");
    MainTabWindow_Coop.Open();
    break;
   case 49:
    Check("dialog-quest-accept", qaQuest != null && qaQuest.State == QuestState.Ongoing, "quest=" + qaQuest?.name + " state=" + qaQuest?.State);
    QaDialogs.Shot("5-done");
    DialogSync.SubmitQa("ability");
    break;
   case 50: {
    // What the ability button (no target) or the targeting cursor ends in: Ability.QueueCastingJob.
    qaAbility = QaDialogs.QaAbility.Length == 0 ? null : (EditAddress.FindThing(QaDialogs.QaAbilityPawn) as Pawn)?.abilities?.GetAbility(DefDatabase<AbilityDef>.GetNamedSilentFail(QaDialogs.QaAbility), false);
    if (qaAbility != null) {
     var target = QaDialogs.QaAbilityTarget(qaAbility);
     qaAbility.QueueCastingJob(target, LocalTargetInfo.Invalid);
     bool castLocally = qaAbility.pawn.CurJob?.ability == qaAbility;
     Log.Message("[RimCoop QA CMD] cast " + qaAbility.def.defName + " at " + target + " (started locally=" + castLocally + ")");
    }
    break;
   }
   case 51: break; // the cast takes its warmup
   case 52:
    if (qaAbility == null) Check("ability-cast", true, "skipped: the active content has no harmless ability to test (run with QA_DLC=1)");
    else {
     bool used = qaAbility.pawn.CurJob?.ability == qaAbility || qaAbility.CooldownTicksRemaining > 0 || qaAbility.Casting;
     Check("ability-cast", used, qaAbility.def.defName + " job=" + qaAbility.pawn.CurJobDef?.defName + " cooldown=" + qaAbility.CooldownTicksRemaining);
    }
    break;
   case 53: {
    // The caravan window's "Send" with one colonist, as its button does (TryFormAndSendCaravan).
    var map = Find.CurrentMap;
    qaCaravanPawn = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Drafted && p.thingIDNumber != pawnId && p.DevelopmentalStage.Adult() && !p.Downed && !p.InMentalState).OrderBy(p => p.thingIDNumber).FirstOrDefault();
    if (qaCaravanPawn == null) { Log.Message("[RimCoop QA CMD] no colonist free for the caravan"); break; }
    var dialog = new Dialog_FormCaravan(map, false, null, false, null);
    AccessTools.Method(typeof(Dialog_FormCaravan), "CalculateAndRecacheTransferables").Invoke(dialog, null);
    // The route planner's choice: towards the nearest other settlement.
    var destination = Find.WorldObjects.Settlements.Where(s => s.Faction != Faction.OfPlayer).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile)).ThenBy(s => s.ID).First().Tile;
    AccessTools.Field(typeof(Dialog_FormCaravan), "startingTile").SetValue(dialog, map.Tile);
    AccessTools.Field(typeof(Dialog_FormCaravan), "destinationTile").SetValue(dialog, destination);
    var list = AccessTools.FieldRefAccess<Dialog_FormCaravan, List<TransferableOneWay>>("transferables")(dialog);
    foreach (var t in list) if (t.CountToTransfer != 0) t.AdjustTo(0);
    var mine = list.FirstOrDefault(t => t.things.Contains(qaCaravanPawn));
    mine?.AdjustTo(1);
    bool sent = (bool)AccessTools.Method(typeof(Dialog_FormCaravan), "TryFormAndSendCaravan").Invoke(dialog, null);
    // When the window refuses (its own checks), the reason is the game's last message.
    string why = sent ? "" : " message='" + (AccessTools.StaticFieldRefAccess<List<Message>>(AccessTools.Field(typeof(Messages), "liveMessages"))().LastOrDefault()?.text ?? "") + "'";
    Log.Message("[RimCoop QA CMD] caravan with " + qaCaravanPawn.LabelShort + " sent=" + sent + " (forming locally=" + (qaCaravanPawn.GetLord()?.LordJob is LordJob_FormAndSendCaravan) + ")" + why);
    break;
   }
   case 54: break;
   case 55: {
    var job = qaCaravanPawn?.GetLord()?.LordJob;
    if (qaCaravanPawn == null) Check("caravan-form", true, "skipped: no free colonist");
    else Check("caravan-form", job is LordJob_FormAndSendCaravan || qaCaravanPawn.GetCaravan() != null, qaCaravanPawn.LabelShort + " lord=" + job?.GetType().Name + " caravan=" + (qaCaravanPawn.GetCaravan() != null));
    DialogSync.SubmitQa("bed");
    break;
   }
   case 56: {
    // The bed's "Assign owner" window: CompAssignableToPawn.TryAssignPawn from this player's click.
    var bed = EditAddress.FindThing(QaDialogs.QaBed) as Building_Bed;
    var pawn = EditAddress.FindThing(QaDialogs.QaBedPawn) as Pawn;
    var comp = bed?.TryGetComp<CompAssignableToPawn>();
    if (comp != null && pawn != null) {
     using (NativeInputEvent.Simulate()) comp.TryAssignPawn(pawn);
     Log.Message("[RimCoop QA CMD] assign " + pawn.LabelShort + " to bed " + bed!.thingIDNumber + " (assigned locally=" + comp.AssignedPawnsForReading.Contains(pawn) + ")");
    } else Log.Message("[RimCoop QA CMD] no QA bed");
    break;
   }
   case 57: {
    var bed = EditAddress.FindThing(QaDialogs.QaBed) as Building_Bed;
    var pawn = EditAddress.FindThing(QaDialogs.QaBedPawn) as Pawn;
    var comp = bed?.TryGetComp<CompAssignableToPawn>();
    Check("call-bed-owner", comp != null && pawn != null && comp.AssignedPawnsForReading.Contains(pawn), "bed=" + bed?.thingIDNumber + " owners=" + (comp == null ? "-" : string.Join(",", comp.AssignedPawnsForReading.Select(p => p.LabelShort))));
    break;
   }
   case 58: {
    // Any other order (not a drafted move or attack): Pawn_JobTracker.TryTakeOrderedJob for an undrafted colonist.
    var map = Find.CurrentMap;
    qaJobPawn = map.mapPawns.FreeColonistsSpawned.Where(p => !p.Drafted && p.GetCaravan() == null && p.GetLord() == null).OrderBy(p => p.thingIDNumber).FirstOrDefault();
    if (qaJobPawn == null) { Log.Message("[RimCoop QA CMD] no undrafted colonist for the job order"); break; }
    qaJobCell = CellFinder.RandomClosewalkCellNear(qaJobPawn.Position, map, 4, c => c != qaJobPawn.Position && c.Standable(map));
    var job = JobMaker.MakeJob(JobDefOf.Goto, qaJobCell);
    using (NativeInputEvent.Simulate()) qaJobPawn.jobs.TryTakeOrderedJob(job, JobTag.Misc);
    Log.Message("[RimCoop QA CMD] ordered " + qaJobPawn.LabelShort + " to " + qaJobCell + " (started locally=" + (qaJobPawn.CurJob == job) + ")");
    break;
   }
   case 59: {
    if (qaJobPawn == null) Check("job-order", true, "skipped: no undrafted colonist");
    else {
     var cur = qaJobPawn.CurJob;
     // The order reached the shared game (QaOrderedJobPatch); the pawn may already have finished or dropped it.
     bool ok = cur != null && cur.def == JobDefOf.Goto && cur.targetA.Cell == qaJobCell && cur.playerForced || qaJobPawn.Position == qaJobCell
      || QaFeatures.OrderedJobs.Contains(qaJobPawn.thingIDNumber + ":Goto:" + qaJobCell);
     Check("job-order", ok, qaJobPawn.LabelShort + " job=" + cur?.def?.defName + " target=" + cur?.targetA.Cell + " want=" + qaJobCell + " at=" + qaJobPawn.Position);
    }
    return true;
   }
  }
  stage++; stageAt = now;
  return false;
 }

 // Host side: what the host sees of the guest's decisions.
 static bool hostPendingDone, hostPresenceDone, hostResolvedDone, hostNameDone, hostNameBothDone;
 static float hostNameBothSeen = -1f;
 static float hostPendingSeen = -1f, hostResolvedSeen = -1f;
 static string hostTreeKey = "";

 static void HostDialogChecks() {
  if (Current.Game == null || !Session.LockstepControllingClock) return;
  float now = Time.realtimeSinceStartup;
  if (!hostPendingDone) {
   var tree = FindPending("sim:", "RimCoop QA");
   if (tree == null) return;
   if (hostPendingSeen < 0f) { hostPendingSeen = now; hostTreeKey = tree.Key; return; }
   if (now - hostPendingSeen < 1.5f) return;
   hostPendingDone = true;
   bool closed = !Find.WindowStack.IsOpen(tree.Window);
   HostCheck("dialog-host-pending", closed && Find.WindowStack.IsOpen<CoopDecisionsWindow>(), "key=" + tree.Key + " notOpenedByItself=" + closed + " panel=" + Find.WindowStack.IsOpen<CoopDecisionsWindow>());
   QaDialogs.Shot("1-panel");
   return;
  }
  if (!hostPresenceDone) {
   var who = Decisions.PresenceOf(hostTreeKey);
   if (who == null || who.Local) { if (!Decisions.IsPending(hostTreeKey)) { hostPresenceDone = true; HostCheck("dialog-host-presence", false, "the decision was answered before the host saw who answers it"); } return; }
   hostPresenceDone = true;
   HostCheck("dialog-host-presence", true, "player='" + who.Player + "' label='" + who.Label + "'");
   QaDialogs.Shot("2-presence");
   return;
  }
  if (!hostResolvedDone) {
   if (Faction.OfPlayer.Name != QaDialogs.TreeA) return;
   // The message is shown on the next frames, after the batch that applied the choice.
   if (hostResolvedSeen < 0f) { hostResolvedSeen = now; return; }
   if (now - hostResolvedSeen < 1f) return;
   hostResolvedDone = true;
   bool told = Session.NoticesShown.Any(n => n.Contains("QA choice A"));
   HostCheck("dialog-host-resolved", !Decisions.IsPending(hostTreeKey) && told, "pendingGone=" + !Decisions.IsPending(hostTreeKey) + " told=" + told);
   MainTabWindow_Coop.Open();
   return;
  }
  if (hostNameDone && !hostNameBothDone && Faction.OfPlayer.Name == QaDialogs.ColonyName2) {
   // Give the settlement part the same few frames the faction part got; both arrive in one batch.
   if (hostNameBothSeen < 0f) { hostNameBothSeen = now; return; }
   if (now - hostNameBothSeen < 1f) return;
   hostNameBothDone = true;
   var settlement = QaSettlement;
   bool gone = !Decisions.PendingList.Any(p => p.Key.StartsWith("name:", StringComparison.Ordinal));
   HostCheck("dialog-host-name-both", settlement?.Name == QaDialogs.SettlementName && gone, "faction='" + Faction.OfPlayer.Name + "' settlement='" + settlement?.Name + "' pendingGone=" + gone);
   return;
  }
  if (!hostNameDone && Faction.OfPlayer.Name == QaDialogs.ColonyName) {
   hostNameDone = true;
   bool gone = !Decisions.PendingList.Any(p => p.Key.StartsWith("name:", StringComparison.Ordinal));
   HostCheck("dialog-host-name", gone, "pendingGone=" + gone);
   QaDialogs.Shot("3-named");
  }
 }

 static void HostCheck(string name, bool ok, string detail) => Log.Message("[RimCoop QA HOSTCHECK] " + name + " " + (ok ? "PASS" : "FAIL") + " " + detail);
}
}
#endif
