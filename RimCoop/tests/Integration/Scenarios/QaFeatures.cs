#if RIMCOOP_QA
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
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
/// QA feature tour (qa/run.sh --features, guest flag -rimcoopqafeatures): every co-op feature of
/// protocols 40–41 is used once by the guest through the same game code the real window, tab, button
/// or menu runs. Each test:
///  1. optionally asks for a test setup ("feat:&lt;setup&gt;"): a QA command that builds what the test
///     needs (a prisoner, an animal, a work spot with bills...) at the same tick on every peer;
///  2. does what the player's click does, on the guest only;
///  3. checks the result on the guest ("[RimCoop QA CHECK] f-... PASS|FAIL");
///  4. asks every peer to describe the result ("fstate:&lt;name&gt;", "[RimCoop QA FSTATE] ..."): the
///     scorer requires the host's description to be identical, so a change made on one copy only fails.
/// </summary>
internal static class QaFeatures {
 internal static bool Enabled => GenCommandLine.CommandLineArgPassed("rimcoopqafeatures");

 sealed class Feature {
  public string Name = "", Need = "";
  public string? Setup;
  public Func<string>[] Steps = new Func<string>[0];
  public Func<(bool ok, string detail)> Verify = () => (false, "no check");
  public Func<string>? State;
  public float VerifyFor = 12f;
 }

 // ---- shared test objects: set by setup commands, identical on every peer ----
 static readonly Dictionary<string, int> ids = new Dictionary<string, int>(StringComparer.Ordinal);
 static readonly HashSet<string> shared = new HashSet<string>(StringComparer.Ordinal);   // written by setups (every peer)
 static readonly Dictionary<string, string> setupErrors = new Dictionary<string, string>(StringComparer.Ordinal);
 static Thing? T(string key) => ids.TryGetValue(key, out int id) ? EditAddress.FindThing(id) : null;
 static Pawn? P(string key) => T(key) as Pawn;
 // The colony's home map on every peer: never whatever map a player happens to be looking at.
 static Map Map => Find.Maps.Where(m => m.IsPlayerHome).OrderBy(m => m.uniqueID).FirstOrDefault() ?? Find.CurrentMap;
 static string Id(Thing? t) => t == null ? "-" : t.thingIDNumber.ToString(CultureInfo.InvariantCulture);
 internal static string SelectedSeen = "", AssemblerStarted = "", PsychicLord = "";
 internal static readonly HashSet<string> OrderedJobs = new HashSet<string>(StringComparer.Ordinal);

 static bool Has(string dlc) => dlc switch {
  "Royalty" => ModsConfig.RoyaltyActive, "Ideology" => ModsConfig.IdeologyActive, "Biotech" => ModsConfig.BiotechActive,
  "Anomaly" => ModsConfig.AnomalyActive, "Odyssey" => ModsConfig.OdysseyActive,
  _ when dlc.StartsWith("mod:", StringComparison.Ordinal) => ModSupport.Active(dlc.Substring(4)),
  _ => true,
 };

 /// <summary>Runs what the interface would run, with the player's input and the interface's ID bookkeeping.</summary>
 static void AsPlayer(Action body) {
  var ids = UiIdCounters.Take();
  try { using (NativeInputEvent.Simulate()) body(); }
  finally { UiIdCounters.Restore(ids); }
 }

 /// <summary>Presses the seed's plant button and "clicks" the cell with the game's targeting cursor.</summary>
 static string AimSeed(Thing seed, IntVec3 cell) {
  Select(seed);
  var button = GizmoInput.Track(seed).OfType<Command_Action>().FirstOrDefault(c => c.action?.Method.DeclaringType == typeof(CompPlantable)) ?? throw new Exception("no plant button");
  AsPlayer(() => button.ProcessInput(new Event()));
  var action = (Action<LocalTargetInfo>?)AccessTools.Field(typeof(Targeter), "action").GetValue(Find.Targeter) ?? throw new Exception("the button opened no cursor (kind " + GizmoInput.Classify(button) + ")");
  AsPlayer(() => action(cell));
  Find.Targeter.StopTargeting();
  return "sent";
 }

 static void Select(params object?[] objects) {
  Find.Selector.ClearSelection();
  foreach (var o in objects) if (o != null) Find.Selector.Select(o, false, false);
 }

 static object? Call(object target, string method, params object?[] args) =>
  AccessTools.Method(target is Type ? (Type)target : target.GetType(), method)!.Invoke(target is Type ? null : target, args);

 static Def EpidemiologyCampaign() {
  var type = AccessTools.TypeByName("MedicalExpansionVaccines.EpidemiologyCampaignDef");
  var defs = (System.Collections.IEnumerable)AccessTools.Property(typeof(DefDatabase<>).MakeGenericType(type), "AllDefsListForReading").GetValue(null);
  return defs.Cast<Def>().OrderBy(def => def.defName, StringComparer.Ordinal).First();
 }

 static GameComponent EpidemiologyComponent() {
  var type = AccessTools.TypeByName("MedicalExpansionVaccines.GameComponent_Epidemiology");
  return (GameComponent)AccessTools.Property(type, "Instance").GetValue(null);
 }

 static bool HasEpidemiologyHistory() {
  var component = EpidemiologyComponent();
  var histories = (System.Collections.IEnumerable)AccessTools.Field(component.GetType(), "histories").GetValue(component);
  var campaign = EpidemiologyCampaign().defName;
  return histories.Cast<object>().Any(history => (string)AccessTools.Field(history.GetType(), "campaignDefName").GetValue(history) == campaign);
 }

 // Run the real details reader through its history lookup even when the OS suspends window rendering.
 static IEnumerable<CodeInstruction> EpidemiologyReadOnlyProbe(IEnumerable<CodeInstruction> instructions) {
  var code = instructions.ToList();
  int background = code.FindIndex(i => i.operand is MethodInfo m && m.DeclaringType == typeof(Widgets) && m.Name == "DrawMenuSection");
  int history = code.FindIndex(i => i.operand is MethodInfo m &&
   (m.Name == "GetHistory" && m.DeclaringType?.FullName == "MedicalExpansionVaccines.GameComponent_Epidemiology" ||
    m.Name == "ReadHistory" && m.DeclaringType?.FullName == "RimCoop.VaccinesEpidemiologyHistoryPatch"));
  if (background < 0 || history <= background) throw new InvalidOperationException("epidemiology details IL changed");
  code[background].opcode = OpCodes.Pop;
  code[background].operand = null;
  code.InsertRange(history + 1, new[] { new CodeInstruction(OpCodes.Pop), new CodeInstruction(OpCodes.Ret) });
  return code;
 }

 // ---- the tests ----------------------------------------------------------------------------
 static List<Feature>? list;
 static List<Feature> All => list ??= Only(Build());
 /// <summary>-rimcoopqaonly=f-a,f-b (QA_ONLY in run.sh): run just these tests.</summary>
 static List<Feature> Only(List<Feature> all) {
  if (!GenCommandLine.TryGetCommandLineArg("rimcoopqaonly", out string only) || string.IsNullOrEmpty(only)) return all;
  var names = new HashSet<string>(only.Split(','), StringComparer.Ordinal);
  return all.Where(x => names.Contains(x.Name)).ToList();
 }

 internal static IEnumerable<string> CheckNames => All.Select(f => f.Name);

 static List<Feature> Build() {
  var f = new List<Feature>();

  // Group A -----------------------------------------------------------------------------------
  f.Add(new Feature {
   Name = "f-prisoner-mode", Setup = "prisoner",
   Steps = new Func<string>[] { () => {
    var p = P("prisoner") ?? throw new Exception("no prisoner: " + Err("prisoner"));
    var wanted = new[] { PrisonerInteractionModeDefOf.AttemptRecruit, PrisonerInteractionModeDefOf.ReduceResistance, PrisonerInteractionModeDefOf.MaintainOnly }.First(d => d != p.guest.ExclusiveInteractionMode);
    ids["prisonerWanted"] = DefDatabase<PrisonerInteractionModeDef>.AllDefsListForReading.IndexOf(wanted);
    AsPlayer(() => p.guest.SetExclusiveInteraction(wanted));   // the prisoner tab's mode list
    return "prisoner " + Id(p) + " mode -> " + wanted.defName;
   } },
   Verify = () => { var p = P("prisoner"); var want = DefDatabase<PrisonerInteractionModeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("prisonerWanted", out int w) ? w : -1); return (p != null && want != null && p.guest.ExclusiveInteractionMode == want, "mode=" + p?.guest.ExclusiveInteractionMode?.defName + " want=" + want?.defName); },
   State = () => P("prisoner")?.guest.ExclusiveInteractionMode?.defName ?? "-",
  });
  f.Add(new Feature {
   Name = "f-animal-training", Setup = "animal",
   Steps = new Func<string>[] { () => {
    var a = P("animal") ?? throw new Exception("no animal: " + Err("animal"));
    AsPlayer(() => a.training.SetWantedRecursive(TrainableDefOf.Obedience, true));   // the animals tab checkbox
    return "training obedience on " + Id(a) + " (locally " + a.training.GetWanted(TrainableDefOf.Obedience) + ")";
   } },
   Verify = () => { var a = P("animal"); return (a != null && a.training.GetWanted(TrainableDefOf.Obedience), "wanted=" + a?.training.GetWanted(TrainableDefOf.Obedience)); },
   State = () => { var a = P("animal"); return a == null ? "-" : string.Join(",", DefDatabase<TrainableDef>.AllDefsListForReading.Where(d => a.training.CanAssignToTrain(d).Accepted).Select(d => d.defName + "=" + a.training.GetWanted(d))); },
  });
  f.Add(new Feature {
   Name = "f-animal-master",
   Steps = new Func<string>[] { () => {
    var a = P("animal") ?? throw new Exception("no animal");
    var master = Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).First();
    ids["master"] = master.thingIDNumber;
    ids["followWanted"] = a.playerSettings.followDrafted ? 0 : 1;
    AsPlayer(() => {
     a.playerSettings.Master = master;                               // the animals tab master menu
     a.playerSettings.followDrafted = !a.playerSettings.followDrafted; // the "follow drafted" box
    });
    return "master " + Id(master) + " follow=" + a.playerSettings.followDrafted;
   } },
   Verify = () => { var a = P("animal"); return (a != null && a.playerSettings.Master?.thingIDNumber == ids["master"] && a.playerSettings.followDrafted == (ids["followWanted"] == 1), "master=" + Id(a?.playerSettings.Master) + " follow=" + a?.playerSettings.followDrafted); },
   State = () => { var a = P("animal"); return a == null ? "-" : Id(a.playerSettings.Master) + "/" + a.playerSettings.followDrafted + "/" + a.playerSettings.followFieldwork; },
  });
  f.Add(new Feature {
   Name = "f-storyteller",
   Steps = new Func<string>[] { () => {
    var d = Find.Storyteller.difficulty;
    ids["threat"] = Mathf.RoundToInt((d.threatScale + 0.25f) * 100f);
    AsPlayer(() => d.threatScale += 0.25f);   // the in-game storyteller page's slider
    return "threat scale -> " + d.threatScale;
   } },
   Verify = () => { var d = Find.Storyteller.difficulty; return (Mathf.RoundToInt(d.threatScale * 100f) == ids["threat"], "threatScale=" + d.threatScale); },
   State = () => Find.Storyteller.def.defName + "/" + Find.Storyteller.difficulty.threatScale.ToString("R", CultureInfo.InvariantCulture),
  });
  f.Add(new Feature {
   Name = "f-devmode-off",
   Steps = new Func<string>[] { () => { DebugSettings.godMode = true; bool dev = Prefs.DevMode; return "dev mode reads " + dev; } },
   Verify = () => { bool dev = Prefs.DevMode; return (!dev && !DebugSettings.godMode, "devMode=" + dev + " godMode=" + DebugSettings.godMode); },
  });
  f.Add(new Feature {
   Name = "f-ideo-role", Need = "Ideology",
   Steps = new Func<string>[] { () => {
    var ideo = Faction.OfPlayer.ideos.PrimaryIdeo;
    foreach (var p in Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber))
     foreach (var role in ideo.PreceptsListForReading.OfType<Precept_Role>().OrderBy(r => r.def.defName))
      if (!role.ChosenPawns().Any() && role.RequirementsMet(p) && ideo.GetRole(p) == null) {
       ids["role"] = ideo.PreceptsListForReading.IndexOf(role); ids["rolePawn"] = p.thingIDNumber;
       AsPlayer(() => role.Assign(p, true));   // the ideoligion window's role assignment
       return "assign " + role.def.defName + " to " + Id(p);
      }
    throw new Exception("no free role for any colonist");
   } },
   Verify = () => { var role = Faction.OfPlayer.ideos.PrimaryIdeo.PreceptsListForReading.ElementAtOrDefault(ids.TryGetValue("role", out int r) ? r : -1) as Precept_Role; return (role != null && role.ChosenPawns().Any(p => p.thingIDNumber == ids["rolePawn"]), "role=" + role?.def.defName + " chosen=" + string.Join(",", role?.ChosenPawns().Select(Id) ?? new string[0])); },
   State = () => string.Join(";", Faction.OfPlayer.ideos.PrimaryIdeo.PreceptsListForReading.OfType<Precept_Role>().Select(r => r.def.defName + "=" + string.Join(",", r.ChosenPawns().Select(Id)))),
  });
  f.Add(new Feature {
   Name = "f-ritual-start", Need = "Ideology", Setup = "ritualspot",
   Steps = new Func<string>[] { () => {
    var spot = T("ritualspot") ?? throw new Exception("no ritual spot: " + Err("ritualspot"));
    var ideo = Faction.OfPlayer.ideos.PrimaryIdeo;
    var tried = new List<string>();
    var initiator = new TargetInfo(FirstColonist);   // the filters take the pawn who starts the ritual and the selected target
    foreach (var ritual in ideo.PreceptsListForReading.OfType<Precept_Ritual>().Where(r => r.isAnytime).OrderBy(r => r.def.defName)) {
     // Only what the ritual spot's own button would offer: a ritual that can use the spot and start now.
     var use = ritual.CanUseTarget(spot, null);
     string? filterReason = null;
     bool filterOk = ritual.targetFilter == null || ritual.targetFilter.CanStart(initiator, spot, out filterReason) && ritual.targetFilter.BestTarget(initiator, spot).Thing == spot;
     string? cannot = !use.canUse ? use.failReason ?? "target" : !filterOk ? filterReason ?? "target filter" : ritual.behavior.CanStartRitualNow(spot, ritual, null, null);
     tried.Add(ritual.def.defName + (cannot == null ? "" : " (" + cannot + ")"));
     if (cannot != null) continue;
     ritual.ShowRitualBeginWindow(spot, null, null, null);   // the ritual spot's "begin" button
     var dialog = Find.WindowStack.WindowOfType<Dialog_BeginRitual>();
     if (dialog == null) continue;
     // The window's begin button is disabled while it lists blocking issues (a missing prisoner, too few people).
     var issues = ((IEnumerable<string>)Call(dialog, "BlockingIssues")!).ToList();
     if (issues.Count > 0) { tried[tried.Count - 1] += " (" + string.Join("; ", issues) + ")"; dialog.Close(false); continue; }
     ids["ritual"] = ideo.PreceptsListForReading.IndexOf(ritual);
     AsPlayer(() => Call(dialog, "Start"));                   // its "begin" button
     dialog.Close(false);
     return "began " + ritual.def.defName;
    }
    throw new Exception("no anytime ritual opened its window (tried " + string.Join(",", tried) + ")");
   } },
   Verify = () => { int n = Map.lordManager.lords.Count(l => l.LordJob is LordJob_Ritual); return (n > 0, "ritual lords=" + n); },
   State = () => string.Join(",", Map.lordManager.lords.Where(l => l.LordJob is LordJob_Ritual).Select(l => ((LordJob_Ritual)l.LordJob).Ritual?.def.defName + ":" + string.Join("+", l.ownedPawns.Select(Id).OrderBy(x => x)))),
  });
  f.Add(new Feature {
   Name = "f-dryad-caste", Need = "Ideology", Setup = "gauranlen",
   Steps = new Func<string>[] { () => {
    var comp = T("gauranlen")?.TryGetComp<CompTreeConnection>() ?? throw new Exception("no gauranlen tree: " + Err("gauranlen"));
    var modes = DefDatabase<GauranlenTreeModeDef>.AllDefsListForReading;
    var wanted = modes.FirstOrDefault(m => m != comp.desiredMode) ?? throw new Exception("no other caste");
    ids["caste"] = modes.IndexOf(wanted);
    var scope = EditWatch.Begin(comp);   // the caste window records its tree like this
    comp.desiredMode = wanted;
    EditWatch.End(scope);
    return "caste -> " + wanted.defName + " (locally " + comp.desiredMode?.defName + ")";
   } },
   Verify = () => { var comp = T("gauranlen")?.TryGetComp<CompTreeConnection>(); var want = DefDatabase<GauranlenTreeModeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("caste", out int c) ? c : -1); return (comp != null && comp.desiredMode == want, "desired=" + comp?.desiredMode?.defName + " want=" + want?.defName); },
   State = () => T("gauranlen")?.TryGetComp<CompTreeConnection>()?.desiredMode?.defName ?? "-",
  });
  f.Add(new Feature {
   Name = "f-ideo-reform", Need = "Ideology",
   Steps = new Func<string>[] { () => {
    var ideo = Faction.OfPlayer.ideos.PrimaryIdeo;
    var dialog = new Dialog_ReformIdeo(ideo);
    var copy = (Ideo)AccessTools.Field(typeof(Dialog_ReformIdeo), "newIdeo").GetValue(dialog);
    copy.name = "QA Reformed";            // the reform window edits its copy
    holders = Holders(ideo);
    AsPlayer(() => IdeoDevelopmentUtility.ApplyChangesToIdeo(ideo, copy));   // its confirm button
    return "reform sent (local name " + ideo.name + ")";
   } },
   Verify = () => { var ideo = Faction.OfPlayer.ideos.PrimaryIdeo; return (ideo.name == "QA Reformed" && (holders == null || holders == Holders(ideo)), "name=" + ideo.name + " holders=" + Holders(ideo) + " precepts=" + ideo.PreceptsListForReading.Count); },
   State = () => { var ideo = Faction.OfPlayer.ideos.PrimaryIdeo; return ideo.name + "/" + string.Join(",", ideo.memes.Select(m => m.defName)) + "/" + string.Join(",", ideo.PreceptsListForReading.Select(p => p.def.defName + ":" + p.Id + (p is Precept_Role role ? "=" + string.Join("+", role.ChosenPawns().Where(x => x != null).Select(x => x.thingIDNumber)) : ""))); },
   VerifyFor = 20f,
  });
  f.Add(new Feature {
   Name = "f-growth-moment", Need = "Biotech", Setup = "child",
   Steps = new Func<string>[] { () => {
    var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_GrowthMoment>().LastOrDefault() ?? throw new Exception("no growth letter: " + Err("child"));
    Call(letter, "TrySetChoices");   // what opening the letter does
    var passions = (List<SkillDef>?)AccessTools.Field(typeof(ChoiceLetter_GrowthMoment), "passionChoices").GetValue(letter) ?? new List<SkillDef>();
    var traits = (List<Trait>?)AccessTools.Field(typeof(ChoiceLetter_GrowthMoment), "traitChoices").GetValue(letter) ?? new List<Trait>();
    int gains = (int)AccessTools.Field(typeof(ChoiceLetter_GrowthMoment), "passionGainsCount").GetValue(letter);
    var skills = passions.Take(gains).ToList();
    var trait = traits.FirstOrDefault();
    AsPlayer(() => letter.MakeChoices(skills, trait));   // the growth moment window's confirm button
    return "chose " + string.Join(",", skills.Select(s => s.defName)) + " / " + trait?.def.defName;
   } },
   Verify = () => { var letter = Find.LetterStack.LettersListForReading.Concat(Find.Archive.ArchivablesListForReading.OfType<Letter>()).OfType<ChoiceLetter_GrowthMoment>().LastOrDefault(); bool made = letter != null && (bool)AccessTools.Field(typeof(ChoiceLetter_GrowthMoment), "choiceMade").GetValue(letter); return (made, "choiceMade=" + made); },
   State = () => { var p = P("child"); return p == null ? "-" : string.Join(",", p.story.traits.allTraits.Select(t => t.def.defName + t.Degree)) + "/" + string.Join(",", p.skills.skills.Select(s => (int)s.passion)); },
  });
  f.Add(new Feature {
   Name = "f-gene-assembler", Need = "Biotech", Setup = "geneassembler",
   Steps = new Func<string>[] { () => {
    var assembler = T("assembler") as Building_GeneAssembler ?? throw new Exception("no gene assembler: " + Err("geneassembler"));
    var pack = T("genepack") as Genepack ?? throw new Exception("no genepack");
    AsPlayer(() => assembler.Start(new List<Genepack> { pack }, 0, "QA xeno", null));   // the assembler window's start button
    return "started with " + Id(pack);
   } },
   // Start ran on this peer with the same arguments (QaAssemblerStartPatch), whatever the assembler does next.
   Verify = () => { var a = T("assembler") as Building_GeneAssembler; return (AssemblerStarted.StartsWith("QA xeno/1", StringComparison.Ordinal), "started='" + AssemblerStarted + "' working=" + a?.Working); },
   State = () => AssemblerStarted,
  });
  f.Add(new Feature {
   Name = "f-psychic-ritual", Need = "Anomaly", Setup = "psyspot",
   Steps = new Func<string>[] { () => {
    var spot = T("psyspot") ?? throw new Exception("no psychic ritual spot: " + Err("psyspot"));
    var init = AccessTools.Method(typeof(PsychicRitualGizmo), "InitializePsychicRitual");
    var tried = new List<string>();
    foreach (var def in DefDatabase<PsychicRitualDef_InvocationCircle>.AllDefsListForReading.OrderBy(d => d.defName)) {
     tried.Add(def.defName);
     init.Invoke(null, new object[] { def, spot });   // the spot's ritual menu
     var dialog = Find.WindowStack.WindowOfType<Dialog_BeginPsychicRitual>();
     if (dialog == null) continue;
     // The window's role list: every free colonist takes a role, as the player would drag them in.
     var assignments = (PsychicRitualRoleAssignments)AccessTools.Field(typeof(Dialog_BeginPsychicRitual), "assignments").GetValue(dialog);
     var free = Map.mapPawns.FreeColonistsSpawned.Where(p => !p.Drafted && p.DevelopmentalStage.Adult()).OrderBy(p => p.thingIDNumber).ToList();
     foreach (var role in assignments.RoleAssignments.Keys.ToList())
      foreach (var p in free) {
       if (assignments.PawnParticipating(p)) continue;
       if (assignments.RoleAssignedCount(role) >= role.MaxCount) break;
       assignments.TryAssign(p, role, out _, default, null);
      }
     assignments.TryAssignAnyUnassigned(free);
     // The test colony has nobody the game accepts as an invoker: give the first role to a colonist
     // directly, as a quest does. The test checks that the start reaches every peer, not the ritual itself.
     var firstRole = assignments.RoleAssignments.Keys.FirstOrDefault();
     if (firstRole != null && assignments.RoleAssignedCount(firstRole) == 0) {
      // The setup's own idle colonist first; anyone else who is free otherwise.
      var candidates = new[] { P("psyInvoker") }.Where(x => x != null).Concat(free).Distinct().ToList();
      foreach (var c in candidates) { try { assignments.AddForcedRole(c!, firstRole, default); break; } catch (Exception) { } }
     }
     var issues = assignments.BlockingIssues().ToList();
     if (issues.Any(i => i.IndexOf("Target", StringComparison.OrdinalIgnoreCase) >= 0)) { tried[tried.Count - 1] += " (" + string.Join("; ", issues) + ")"; dialog.Close(false); continue; }
     AsPlayer(() => Call(dialog, "Start"));            // its "begin" button
     dialog.Close(false);
     return "began " + def.defName;
    }
    throw new Exception("no psychic ritual window opened (tried " + string.Join(",", tried) + ")");
   } },
   // The shared game made the ritual's lord with the same roles (QaPsychicLordPatch); the ritual itself may end at once.
   Verify = () => (PsychicLord.Length > 0, "lord='" + PsychicLord + "' now=" + Map.lordManager.lords.Count(l => l.LordJob is LordJob_PsychicRitual)),
   State = () => PsychicLord,
  });
  f.Add(new Feature {
   Name = "f-royal-permit", Need = "Royalty", Setup = "permit",
   Steps = new Func<string>[] {
    () => {
     var p = P("permitPawn") ?? throw new Exception("no titled pawn: " + Err("permit"));
     var permit = DefDatabase<RoyalTitlePermitDef>.AllDefsListForReading[ids["permit"]];
     var worker = (RoyalTitlePermitWorker_Targeted)permit.Worker;
     var options = worker.GetRoyalAidOptions(Map, p, Faction.OfEmpire).ToList();
     var option = options.FirstOrDefault(o => !o.Disabled && o.action != null) ?? throw new Exception("permit options: " + string.Join(" | ", options.Select(o => o.Label + (o.Disabled ? " (disabled)" : ""))));
     option.action();   // the permit menu's choice
     var box = Find.WindowStack.WindowOfType<Dialog_MessageBox>();
     if (box != null) { box.buttonAAction?.Invoke(); box.Close(false); }
     return "permit " + permit.defName + " targeting=" + Find.Targeter.IsTargeting;
    },
    () => {
     var p = P("permitPawn")!;
     var permit = DefDatabase<RoyalTitlePermitDef>.AllDefsListForReading[ids["permit"]];
     var worker = (RoyalTitlePermitWorker_Targeted)permit.Worker;
     var cell = GenRadial.RadialCellsAround(p.Position, 8f, true).First(c => c.InBounds(Map) && c.Standable(Map) && !c.Roofed(Map) && c.GetFirstBuilding(Map) == null && c.DistanceTo(p.Position) > 3f);
     AsPlayer(() => worker.OrderForceTarget(cell));   // the targeting cursor's click
     Find.Targeter.StopTargeting();
     return "target " + cell;
    },
   },
   Verify = () => { var p = P("permitPawn"); var fp = p?.royalty.GetPermit(DefDatabase<RoyalTitlePermitDef>.AllDefsListForReading[ids["permit"]], Faction.OfEmpire); return (fp != null && fp.LastUsedTick > 0, "lastUsedTick=" + fp?.LastUsedTick); },
   State = () => { var p = P("permitPawn"); var fp = p?.royalty.GetPermit(DefDatabase<RoyalTitlePermitDef>.AllDefsListForReading[ids["permit"]], Faction.OfEmpire); return fp == null ? "-" : fp.LastUsedTick + "/" + Map.listerThings.ThingsInGroup(ThingRequestGroup.ActiveTransporter).Count; },
  });

  // Group B -----------------------------------------------------------------------------------
  f.Add(new Feature {
   Name = "f-surgery",
   Steps = new Func<string>[] { () => {
    var p = Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber).Last();
    foreach (var recipe in p.def.AllRecipes.Where(r => r.AvailableNow && r.targetsBodyPart).OrderBy(r => r.defName)) {
     var part = recipe.Worker.GetPartsToApplyOn(p, recipe).FirstOrDefault();
     if (part == null) continue;
     ids["surgeryPawn"] = p.thingIDNumber; ids["surgeryRecipe"] = DefDatabase<RecipeDef>.AllDefsListForReading.IndexOf(recipe); ids["surgeryPart"] = p.RaceProps.body.AllParts.IndexOf(part);
     AsPlayer(() => HealthCardUtility.CreateSurgeryBill(p, recipe, part, null, false));   // the health tab's operation menu
     return recipe.defName + " on " + part.def.defName + " of " + Id(p);
    }
    throw new Exception("no operation available");
   } },
   Verify = () => { var p = EditAddress.FindThing(ids.TryGetValue("surgeryPawn", out int id) ? id : -1) as Pawn; var r = DefDatabase<RecipeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("surgeryRecipe", out int ri) ? ri : -1); bool ok = p != null && p.BillStack.Bills.OfType<Bill_Medical>().Any(b => b.recipe == r && b.Part != null && p.RaceProps.body.AllParts.IndexOf(b.Part) == ids["surgeryPart"]); return (ok, "bills=" + string.Join(",", p?.BillStack.Bills.Select(b => b.recipe.defName + "@" + (b as Bill_Medical)?.Part?.def.defName) ?? new string[0])); },
   State = () => MedicalBills(),
  });
  f.Add(new Feature {
   Name = "f-bill-on-pawn",
   Steps = new Func<string>[] { () => {
    var p = Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber).Last();
    var recipe = p.def.AllRecipes.Where(r => r.AvailableNow && !r.targetsBodyPart).OrderBy(r => r.defName).FirstOrDefault() ?? throw new Exception("no recipe without a body part");
    ids["pawnBillRecipe"] = DefDatabase<RecipeDef>.AllDefsListForReading.IndexOf(recipe); ids["pawnBillPawn"] = p.thingIDNumber;
    AsPlayer(() => p.BillStack.AddBill(new Bill_Medical(recipe, null)));   // a bill added to a pawn directly (mods do this)
    return recipe.defName + " on " + Id(p);
   } },
   Verify = () => { var p = EditAddress.FindThing(ids.TryGetValue("pawnBillPawn", out int id) ? id : -1) as Pawn; var r = DefDatabase<RecipeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("pawnBillRecipe", out int ri) ? ri : -1); return (p != null && p.BillStack.Bills.Any(b => b.recipe == r), "bills=" + string.Join(",", p?.BillStack.Bills.Select(b => b.recipe.defName) ?? new string[0])); },
   State = () => MedicalBills(),
  });
  f.Add(new Feature {
   Name = "f-bill-reorder", Setup = "craftspot",
   Steps = new Func<string>[] { () => {
    var spot = T("craftspot") as Building_WorkTable ?? throw new Exception("no crafting spot: " + Err("craftspot"));
    var first = spot.billStack.Bills[0];
    ids["movedBill"] = BillId(first);
    AsPlayer(() => spot.billStack.Reorder(first, 2));   // dragging a bill two places down
    return "moved " + first.GetUniqueLoadID() + " by 2";
   } },
   Verify = () => { var spot = T("craftspot") as Building_WorkTable; int at = spot == null ? -1 : spot.billStack.Bills.FindIndex(b => BillId(b) == ids["movedBill"]); return (at == 2, "index=" + at + " order=" + Bills(spot)); },
   State = () => Bills(T("craftspot") as Building_WorkTable),
  });
  f.Add(new Feature {
   Name = "f-bill-paste",
   Steps = new Func<string>[] { () => {
    var spot = T("craftspot") as Building_WorkTable ?? throw new Exception("no crafting spot");
    AsPlayer(() => {
     var copy = (Bill_Production)spot.billStack.Bills[0].Clone();   // the bill's copy button
     copy.repeatMode = BillRepeatModeDefOf.TargetCount; copy.targetCount = 7; copy.ingredientSearchRadius = 33f;
     BillUtility.Clipboard = copy;
     var pasted = BillUtility.Clipboard.Clone();                        // the bills tab's paste button
     pasted.InitializeAfterClone();
     spot.billStack.AddBill(pasted);
    });
    return "pasted onto " + Id(spot);
   } },
   Verify = () => { var spot = T("craftspot") as Building_WorkTable; var last = spot?.billStack.Bills.LastOrDefault() as Bill_Production; return (spot != null && spot.billStack.Count == 4 && last != null && last.targetCount == 7 && last.repeatMode == BillRepeatModeDefOf.TargetCount && Mathf.Approximately(last.ingredientSearchRadius, 33f), "count=" + spot?.billStack.Count + " last=" + last?.targetCount + "/" + last?.repeatMode?.defName + "/" + last?.ingredientSearchRadius); },
   State = () => Bills(T("craftspot") as Building_WorkTable),
  });
  // Andromeda's mods (RimCoop Connector, AndromedaSupport): the places their windows write to the game directly.
  f.Add(new Feature {
   Name = "f-andromeda-bill-paste", Need = "mod:Andromeda.NiceBillTab", Setup = "craftspot",
   Steps = new Func<string>[] { () => {
    var spot = T("craftspot") as Building_WorkTable ?? throw new Exception("no crafting spot: " + Err("craftspot"));
    var drawer = AccessTools.TypeByName("NiceBillTab.TabBillsDrawer") ?? throw new Exception("Nice Bill Tab is not loaded");
    var insert = AccessTools.Method(drawer, "InsertBill") ?? throw new Exception("InsertBill missing");
    ids["pastedRecipe"] = DefDatabase<RecipeDef>.AllDefsListForReading.IndexOf(spot.billStack.Bills[0].recipe);
    AsPlayer(() => {
     var copy = spot.billStack.Bills[0].Clone(); copy.InitializeAfterClone();
     insert.Invoke(null, new object[] { spot, copy, 1 });   // the mod's paste into the middle of the list
    });
    return "pasted at 1 onto " + Id(spot);
   } },
   Verify = () => { var spot = T("craftspot") as Building_WorkTable; var r = DefDatabase<RecipeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("pastedRecipe", out int ri) ? ri : -1); bool ok = spot != null && spot.billStack.Count == 4 && spot.billStack.Bills.Any(b => b.recipe == r); return (ok, "count=" + spot?.billStack.Count + " order=" + Bills(spot)); },
   State = () => Bills(T("craftspot") as Building_WorkTable),
  });
  f.Add(new Feature {
   Name = "f-andromeda-bill-new", Need = "mod:Andromeda.NiceBillTab", Setup = "craftspot",
   Steps = new Func<string>[] { () => {
    var spot = T("craftspot") as Building_WorkTable ?? throw new Exception("no crafting spot: " + Err("craftspot"));
    var utils = AccessTools.TypeByName("NiceBillTab.Utils") ?? throw new Exception("Nice Bill Tab is not loaded");
    var add = AccessTools.Method(utils, "TryAddBillToQueue") ?? throw new Exception("TryAddBillToQueue missing");
    var recipe = spot.def.AllRecipes.Where(r => r.AvailableNow && r.products.Count > 0).OrderBy(r => r.defName).Last();
    ids["newRecipe"] = DefDatabase<RecipeDef>.AllDefsListForReading.IndexOf(recipe);
    AsPlayer(() => add.Invoke(null, new object[] { spot, recipe, 5, spot.Map }));   // "add 5" in the mod's recipe list
    return recipe.defName + " x5 on " + Id(spot);
   } },
   Verify = () => { var spot = T("craftspot") as Building_WorkTable; var r = DefDatabase<RecipeDef>.AllDefsListForReading.ElementAtOrDefault(ids.TryGetValue("newRecipe", out int ri) ? ri : -1); bool ok = spot != null && spot.billStack.Count == 4 && spot.billStack.Bills.Any(b => b.recipe == r && b is Bill_Production); return (ok, "count=" + spot?.billStack.Count + " order=" + Bills(spot)); },
   State = () => Bills(T("craftspot") as Building_WorkTable) + "|" + string.Join(",", ((T("craftspot") as Building_WorkTable)?.billStack.Bills.OfType<Bill_Production>().Select(b => b.repeatMode.defName + ":" + b.repeatCount) ?? new string[0])),
  });
  f.Add(new Feature {
   Name = "f-vaccines-history", Need = "mod:onofre150.me.vaccines",
   Steps = new Func<string>[] { () => {
    var campaign = EpidemiologyCampaign();
    if (HasEpidemiologyHistory()) throw new Exception("fixture already has a history for " + campaign.defName);
    var window = AccessTools.TypeByName("MedicalExpansionVaccines.MainTabWindow_Epidemiology");
    var draw = AccessTools.DeclaredMethod(window, "DrawCampaignDetails");
    var qa = new Harmony("local.rimcoop.qa.vaccines");
    var transpiler = new HarmonyMethod(typeof(QaFeatures), nameof(EpidemiologyReadOnlyProbe)) { priority = Priority.Last };
    qa.Patch(draw, transpiler: transpiler);
    try { draw.Invoke(null, new object[] { new Rect(), EpidemiologyComponent(), campaign }); }
    finally { qa.Unpatch(draw, HarmonyPatchType.Transpiler, qa.Id); }
    return "read epidemiology details for " + campaign.defName;
   } },
   Verify = () => (!HasEpidemiologyHistory(), "saved history for " + EpidemiologyCampaign().defName + "=" + HasEpidemiologyHistory()),
   State = () => "saved history=" + HasEpidemiologyHistory(),
  });
  f.Add(new Feature {
   Name = "f-andromeda-health", Need = "mod:Andromeda.NiceHealthTab",
   Steps = new Func<string>[] { () => {
    var p = Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber).Last();
    var sync = AccessTools.TypeByName("NiceHealthTab.NHTSync") ?? throw new Exception("Nice Health Tab is not loaded");
    var recipe = p.def.AllRecipes.Where(r => r.AvailableNow && !r.targetsBodyPart).OrderBy(r => r.defName).FirstOrDefault() ?? throw new Exception("no recipe without a body part");
    ids["nhtPawn"] = p.thingIDNumber;
    var policy = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.OrderBy(x => x.id).First(x => x != p.foodRestriction.CurrentFoodPolicy);
    ids["nhtPolicy"] = policy.id; ids["nhtSelfTend"] = p.playerSettings.selfTend ? 0 : 1;
    AsPlayer(() => p.BillStack.AddBill(new Bill_Medical(recipe, null)));   // an operation, as the tab's menu adds it
    return recipe.defName + " on " + Id(p);
   }, () => {
    var p = EditAddress.FindThing(ids["nhtPawn"]) as Pawn ?? throw new Exception("no pawn");
    var sync = AccessTools.TypeByName("NiceHealthTab.NHTSync")!;
    var policy = Current.Game.foodRestrictionDatabase.AllFoodRestrictions.First(x => x.id == ids["nhtPolicy"]);
    AsPlayer(() => {
     AccessTools.Method(sync, "SetSelfTend").Invoke(null, new object[] { p, ids["nhtSelfTend"] == 1 });
     AccessTools.Method(sync, "SetFoodPolicy").Invoke(null, new object[] { p, policy.id });
     AccessTools.Method(sync, "SetBillSuspended").Invoke(null, new object[] { p, 0, true });
    });
    return "selfTend " + (ids["nhtSelfTend"] == 1) + ", food policy " + policy.id + ", operation 0 paused";
   } },
   Verify = () => { var p = EditAddress.FindThing(ids.TryGetValue("nhtPawn", out int id) ? id : -1) as Pawn; bool ok = p != null && p.playerSettings.selfTend == (ids["nhtSelfTend"] == 1) && p.foodRestriction.CurrentFoodPolicy.id == ids["nhtPolicy"] && p.BillStack.Bills.Count > 0 && p.BillStack.Bills[0].suspended; return (ok, "selfTend=" + p?.playerSettings.selfTend + " policy=" + p?.foodRestriction.CurrentFoodPolicy.id + " suspended=" + p?.BillStack.Bills.FirstOrDefault()?.suspended); },
   State = () => { var p = Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber).Last(); return p == null ? "-" : p.playerSettings.selfTend + "/" + p.foodRestriction.CurrentFoodPolicy.id + "/" + string.Join(",", p.BillStack.Bills.Select(b => b.recipe.defName + ":" + b.suspended)); },
  });
  f.Add(new Feature {
   Name = "f-andromeda-help-me-build", Need = "mod:Andromeda.HelpMeBuild", Setup = "helpbuild",
   Steps = new Func<string>[] { () => {
    var blueprint = T("helpBlueprint") ?? throw new Exception("no blueprint: " + Err("helpbuild"));
    ids["helpBillsBefore"] = TableBills();
    Select(blueprint);
    var gizmos = GizmoInput.Track(blueprint).ToList();
    var button = gizmos.OfType<Command_Action>().FirstOrDefault(c => c.action?.Method.DeclaringType?.FullName?.Contains("AndromedaSupport") == true) ?? throw new Exception("the mod's button is not on the blueprint (or not replaced by RimCoop Connector); mod Active=" + AccessTools.Field(AccessTools.TypeByName("HelpMeBuild.GizmoPatchBlueprint"), "Active")?.GetValue(null) + " cached=" + (AccessTools.Field(AccessTools.TypeByName("HelpMeBuild.GizmoPatchBlueprint"), "cachedIngredients")?.GetValue(null) as System.Collections.ICollection)?.Count + " cost=" + string.Join(",", (blueprint as Blueprint_Build)?.TotalMaterialCost().Select(c => c.thingDef.defName + c.count) ?? new string[0]) + "; gizmos: " + string.Join(" | ", gizmos.Select(g => g.GetType().Name + ":" + (g as Command)?.defaultLabel + ":" + ((g as Command_Action)?.action?.Method.DeclaringType?.FullName))));
    button.ProcessInput(new Event());   // the gizmo grid's press
    return "pressed (kind " + GizmoInput.Classify(button) + ")";
   } },
   Verify = () => (TableBills() > ids["helpBillsBefore"], "bills " + ids["helpBillsBefore"] + " -> " + TableBills() + HelpDiag()),
   State = () => string.Join(",", AllTables().Where(t => t.billStack.Count > 0).Select(t => Id(t) + ":" + t.def.defName + "=" + t.billStack.Count)),
  });
  f.Add(new Feature {
   Name = "f-gizmo-selection",
   Steps = new Func<string>[] { () => {
    var bed = EditAddress.FindThing(QaDialogs.QaBed) ?? throw new Exception("no QA bed");
    var colonist = Map.mapPawns.FreeColonistsSpawned.OrderBy(x => x.thingIDNumber).First();
    Select(bed, colonist);
    ids["selBed"] = bed.thingIDNumber; ids["selPawn"] = colonist.thingIDNumber;
    var button = GizmoInput.Track(bed).OfType<Command_Action>().FirstOrDefault(c => c.action?.Method.Name == nameof(QaSelectionButton)) ?? throw new Exception("QA selection button missing");
    button.ProcessInput(new Event());   // the gizmo grid's press
    return "pressed with " + Find.Selector.NumSelected + " selected (kind " + GizmoInput.Classify(button) + ")";
   } },
   Verify = () => { string want = string.Join(",", new[] { ids["selBed"], ids["selPawn"] }.OrderBy(x => x)); return (SelectedSeen == want, "seen=" + SelectedSeen + " want=" + want); },
   State = () => SelectedSeen,
  });
  f.Add(new Feature {
   Name = "f-plant-water", Need = "Ideology", Setup = "seed",
   Steps = new Func<string>[] {
    () => {
     var seed = T("seed") ?? throw new Exception("no seed: " + Err("seed"));
     var water = new IntVec3(ids["waterX"], 0, ids["waterZ"]);
     return "seed " + Id(seed) + " at water " + water + ": " + AimSeed(seed, water);
    },
    () => {
     var seed = T("seed")!;
     var comp = ((ThingWithComps)seed).GetComp<CompPlantable>();
     var land = GenRadial.RadialCellsAround(seed.Position, 30f, false).First(c => c.InBounds(Map) && comp.ValidateTarget(c) && !(bool)AccessTools.Method(typeof(CompPlantable), "ConnectionStrengthReducedByNearbyBuilding").Invoke(comp, new object?[] { c, null }));
     ids["landX"] = land.x; ids["landZ"] = land.z;
     return "land " + land + ": " + AimSeed(seed, land);
    },
   },
   Verify = () => {
    var cells = ((ThingWithComps?)T("seed"))?.GetComp<CompPlantable>()?.PlantCells;
    var land = new IntVec3(ids.TryGetValue("landX", out var x) ? x : -1, 0, ids.TryGetValue("landZ", out var z) ? z : -1);
    return (cells != null && cells.Count == 1 && cells[0] == land, "cells=" + (cells == null ? "-" : string.Join(";", cells)) + " want=" + land);
   },
   State = () => string.Join(";", ((ThingWithComps?)T("seed"))?.GetComp<CompPlantable>()?.PlantCells ?? new List<IntVec3>()),
  });
  f.Add(new Feature {
   Name = "f-gear-drop", Setup = "gear",
   Steps = new Func<string>[] { () => {
    var p = P("gearPawn") ?? throw new Exception("no gear pawn: " + Err("gear"));
    var item = T("gearItem") ?? throw new Exception("no inventory item");
    Select(p);
    var tab = new ITab_Pawn_Gear();
    AsPlayer(() => Call(tab, "InterfaceDrop", item));   // the gear tab's drop button
    return "drop " + Id(item) + " from " + Id(p);
   } },
   Verify = () => { var p = P("gearPawn"); var item = T("gearItem"); return (p != null && item != null && !p.inventory.innerContainer.Contains(item), "inInventory=" + (p != null && item != null && p.inventory.innerContainer.Contains(item)) + " spawned=" + item?.Spawned); },
   State = () => { var item = T("gearItem"); return item == null ? "-" : item.Spawned + "@" + (item.Spawned ? item.Position.ToString() : "-") + "/" + item.stackCount; },
  });
  f.Add(new Feature {
   Name = "f-gear-eat",
   Steps = new Func<string>[] { () => {
    var p = P("gearPawn") ?? throw new Exception("no gear pawn");
    var food = T("gearFood") ?? throw new Exception("no food in inventory");
    Select(p);
    var tab = new ITab_Pawn_Gear();
    AsPlayer(() => Call(tab, "InterfaceIngest", food));   // the gear tab's eat button
    return "eat " + Id(food);
   } },
   Verify = () => { var p = P("gearPawn"); return (p != null && p.CurJobDef == JobDefOf.Ingest, "job=" + p?.CurJobDef?.defName); },
   State = () => { var p = P("gearPawn"); return p?.CurJobDef?.defName + "/" + Id(p?.CurJob?.targetA.Thing); },
  });
  f.Add(new Feature {
   Name = "f-fire-at-ground", Setup = "gunner",
   Steps = new Func<string>[] { () => {
    var p = P("gunner") ?? throw new Exception("no gunner: " + Err("gunner"));
    var verb = p.equipment?.PrimaryEq?.PrimaryVerb ?? throw new Exception("no weapon verb");
    var cell = GenRadial.RadialCellsAround(p.Position, 9f, false).Where(c => c.InBounds(Map) && c.DistanceTo(p.Position) > 4f && c.GetFirstPawn(Map) == null && verb.CanHitTarget(c)).OrderBy(c => c.x * 1000 + c.z).First();
    ids["groundX"] = cell.x; ids["groundZ"] = cell.z;
    AsPlayer(() => verb.OrderForceTarget(cell));   // the attack button's cursor on a cell
    return "fire at " + cell + " (locally " + p.CurJobDef?.defName + ")";
   } },
   Verify = () => { var p = P("gunner"); var job = p?.CurJob; bool ok = job != null && job.def == JobDefOf.AttackStatic && job.targetA.Cell == new IntVec3(ids["groundX"], 0, ids["groundZ"]); return (ok, "job=" + job?.def?.defName + " target=" + job?.targetA); },
   State = () => { var p = P("gunner"); return p?.CurJobDef?.defName + "@" + p?.CurJob?.targetA.Cell; },
  });
  f.Add(new Feature {
   Name = "f-storage-group", Setup = "shelf",
   Steps = new Func<string>[] { () => {
    var shelf = T("shelf") ?? throw new Exception("no shelf: " + Err("shelf"));
    var dialog = new Dialog_RenameBuildingStorage_CreateNew((IStorageGroupMember)shelf);
    Call(dialog, "OnRenamed", "QA group");   // the storage tab's "new link group" dialog accepting a name
    return "new group for " + Id(shelf);
   } },
   Verify = () => { var m = T("shelf") as IStorageGroupMember; return (m?.Group != null && m.Group.RenamableLabel == "QA group", "group=" + m?.Group?.RenamableLabel); },
   State = () => (T("shelf") as IStorageGroupMember)?.Group?.RenamableLabel ?? "-",
  });
  // The forbid button of one selected item, then of two at once (the grid presses the grouped button once per item).
  foreach (bool both in new[] { false, true }) {
   string name = both ? "f-forbid-group" : "f-forbid-button";
   f.Add(new Feature {
    Name = name, Setup = "forbid",
    Steps = new Func<string>[] { () => {
     var items = (both ? new[] { "itemA", "itemB" } : new[] { "itemA" }).Select(k => T(k) as ThingWithComps ?? throw new Exception("no item: " + Err("forbid"))).ToList();
     foreach (var i in items) if (i.IsForbidden(Faction.OfPlayer)) throw new Exception("already forbidden: " + Id(i));
     Select(items.Cast<object>().ToArray());
     var buttons = items.Select(i => GizmoInput.Track(i).OfType<Command_Toggle>().FirstOrDefault(c => c.hotKey == KeyBindingDefOf.Command_ItemForbid) ?? throw new Exception("no forbid button on " + i.def.defName)).ToList();
     foreach (var i in items) GizmoInput.Track(i).ToList();   // the grid builds every selected object's buttons before a click
     foreach (var b in buttons) b.ProcessInput(new Event());
     return "pressed " + buttons.Count + " (kind " + GizmoInput.Classify(buttons[0]) + ")";
    } },
    Verify = () => { string got = ForbidState(both); return (got == (both ? "True,True" : "True"), "forbidden=" + got); },
    State = () => ForbidState(both),
   });
  }
  // The storage "link settings" button with two shelves selected.
  f.Add(new Feature {
   Name = "f-storage-link", Setup = "shelves",
   Steps = new Func<string>[] { () => {
    var shelves = new[] { "shelfA", "shelfB" }.Select(k => T(k) as Building_Storage ?? throw new Exception("no shelf: " + Err("shelves"))).ToList();
    Select(shelves.Cast<object>().ToArray());
    string label = "LinkStorageSettings".Translate().ToString();
    var buttons = shelves.Select(x => GizmoInput.Track(x).OfType<Command_Action>().FirstOrDefault(c => c.defaultLabel == label) ?? throw new Exception("no link button")).ToList();
    foreach (var b in buttons) b.ProcessInput(new Event());
    return "pressed " + buttons.Count;
   } },
   Verify = () => { string got = LinkState(); return (got == "linked:2", got); },
   State = () => LinkState(),
  });
  f.Add(new Feature {
   Name = "f-mod-filter",
   Steps = new Func<string>[] { () => {
    var shelf = T("shelf") as Building_Storage ?? throw new Exception("no shelf");
    Select(shelf);
    var filter = shelf.GetStoreSettings().filter;
    var owner = NativeThingFilterGuardPatch.OwnerOf(filter) ?? throw new Exception("filter owner not found");
    bool allow = !filter.Allows(ThingDefOf.Steel);
    ids["steelAllowed"] = allow ? 1 : 0;
    var scope = EditWatch.Begin(owner);   // what the filter in a mod's window is recorded by
    filter.SetAllow(ThingDefOf.Steel, allow);
    EditWatch.End(scope);
    return "steel allowed -> " + allow + " (owner " + EditAddress.Of(owner) + ")";
   } },
   Verify = () => { var shelf = T("shelf") as Building_Storage; bool now = shelf != null && shelf.GetStoreSettings().filter.Allows(ThingDefOf.Steel); return (shelf != null && now == (ids["steelAllowed"] == 1), "steel=" + now); },
   State = () => { var shelf = T("shelf") as Building_Storage; return shelf == null ? "-" : shelf.GetStoreSettings().filter.Allows(ThingDefOf.Steel) + "/" + shelf.GetStoreSettings().filter.AllowedDefCount; },
  });
  f.Add(new Feature {
   Name = "f-place-designator",
   Steps = new Func<string>[] { () => {
    var bed = EditAddress.FindThing(QaDialogs.QaBed) ?? throw new Exception("no QA bed");
    Select(bed);
    var designator = GizmoInput.Track(bed).OfType<QaPlaceDesignator>().FirstOrDefault() ?? throw new Exception("QA placement button missing");
    AccessTools.Field(typeof(Designator_Place), "placingRot").SetValue(designator, Rot4.East);
    // A cell the placement cursor accepts for this bed (free is not enough: terrain, roofs, neighbours and fog also count).
    var cell = GenRadial.RadialCellsAround(bed.Position, 14f, true).Where(c => c.DistanceTo(bed.Position) >= 3f && designator.CanDesignateCell(c).Accepted && c.GetThingList(Map).All(t => !(t is Pawn))).Select(c => (IntVec3?)c).FirstOrDefault()
     ?? throw new Exception("no cell near the QA bed accepts a bed blueprint");
    ids["placeX"] = cell.x; ids["placeZ"] = cell.z;
    var accepted = designator.CanDesignateCell(cell);   // what the cursor would show
    AsPlayer(() => designator.DesignateSingleCell(cell));   // the placement cursor's click
    return "place at " + cell + " facing east (map " + Map.uniqueID + ", bed map " + bed.Map?.uniqueID + ", accepted=" + accepted.Accepted + " " + accepted.Reason + ")";
   } },
   Verify = () => { var c = new IntVec3(ids["placeX"], 0, ids["placeZ"]); var bp = c.GetThingList(Map).OfType<Blueprint_Build>().FirstOrDefault(); return (bp != null && bp.Rotation == Rot4.East, "blueprint=" + bp?.def.defName + " rot=" + bp?.Rotation); },
   // Only shared facts: every bed blueprint facing east, wherever it is.
   State = () => string.Join(",", Map.listerThings.AllThings.OfType<Blueprint_Build>().Where(b => b.def.entityDefToBuild == ThingDefOf.Bed && b.Rotation == Rot4.East).Select(b => b.Position.ToString()).OrderBy(x => x)),
  });
  f.Add(new Feature {
   Name = "f-world-target-menu",
   Steps = new Func<string>[] {
    () => {
     var bed = EditAddress.FindThing(QaDialogs.QaBed) ?? throw new Exception("no QA bed");
     Select(bed);
     var button = GizmoInput.Track(bed).OfType<Command_Action>().FirstOrDefault(c => c.action?.Method.Name == nameof(QaWorldButton)) ?? throw new Exception("QA world button missing");
     button.ProcessInput(new Event());   // the button opens the world-map cursor
     var action = AccessTools.Field(typeof(WorldTargeter), "action").GetValue(Find.WorldTargeter) as Func<GlobalTargetInfo, bool> ?? throw new Exception("world cursor did not start");
     var tile = Find.WorldObjects.Settlements.OrderBy(s => s.ID).First().Tile;
     action(new GlobalTargetInfo(tile));   // the click on the world map
     Find.WorldTargeter.StopTargeting();
     return "picked tile " + tile;
    },
    () => {
     var menu = Find.WindowStack.Windows.OfType<FloatMenu>().FirstOrDefault(m => NativeGizmoMenus.Options(m).Any(o => o.Label == "QA world B")) ?? throw new Exception("the menu did not come back to this player");
     var option = NativeGizmoMenus.Options(menu).First(o => o.Label == "QA world B");
     option.Chosen(true, menu);   // the player's choice in that menu
     menu.Close(false);
     return "chose QA world B";
    },
   },
   Verify = () => (Faction.OfPlayer.Name == "QA world option 1", "faction='" + Faction.OfPlayer.Name + "'"),
   State = () => Faction.OfPlayer.Name,
  });
  f.Add(new Feature {
   Name = "f-caravan-policy", Setup = "caravan",
   Steps = new Func<string>[] { () => {
    var p = P("caravanPawn") ?? throw new Exception("no caravan pawn: " + Err("caravan"));
    var other = Current.Game.outfitDatabase.AllOutfits.First(o => o != p.outfits.CurrentApparelPolicy);
    ids["caravanPolicy"] = other.id;
    AsPlayer(() => p.outfits.CurrentApparelPolicy = other);   // the caravan's assign tab
    return "policy " + other.label + " for " + Id(p);
   } },
   Verify = () => { var p = P("caravanPawn"); return (p != null && p.outfits.CurrentApparelPolicy?.id == ids["caravanPolicy"], "policy=" + p?.outfits.CurrentApparelPolicy?.id); },
   State = () => P("caravanPawn")?.outfits.CurrentApparelPolicy?.id.ToString() ?? "-",
  });
  f.Add(new Feature {
   Name = "f-world-menu",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan");
    // The nearest friendly settlement the caravan can reach (a random one may sit across a sea or a mountain range: "The caravan cannot go there").
    var settlement = Find.WorldObjects.Settlements.Where(s => s.Faction != null && !s.Faction.IsPlayer && !s.Faction.HostileTo(Faction.OfPlayer) && Find.WorldReachability.CanReach(caravan, s.Tile)).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(caravan.Tile, s.Tile)).ThenBy(s => s.ID).FirstOrDefault() ?? throw new Exception("no friendly settlement the caravan can reach");
    var options = WorldMenuSync.Options(caravan, new WorldObject[] { settlement });
    var option = options.FirstOrDefault(o => !o.Disabled && o.action != null) ?? throw new Exception("no menu option: " + string.Join(" | ", options.Select(o => o.Label)));
    ids["menuTarget"] = settlement.ID;
    AsPlayer(() => option.action());   // the world map's right-click menu
    return "chose '" + option.Label + "' at " + settlement.Label;
   } },
   Verify = () => { var c = Caravan(); var s = Find.WorldObjects.AllWorldObjects.FirstOrDefault(o => o.ID == ids["menuTarget"]); return (c != null && s != null && c.pather.Moving && c.pather.Destination == s.Tile, "moving=" + c?.pather.Moving + " dest=" + c?.pather.Destination + " want=" + s?.Tile + " action=" + c?.pather.ArrivalAction?.GetType().Name); },
   State = () => { var c = Caravan(); return c == null ? "-" : c.pather.Destination + "/" + c.pather.ArrivalAction?.GetType().Name; },
  });
  f.Add(new Feature {
   Name = "f-arrival-action",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan");
    var target = Find.WorldObjects.Settlements.Where(s => s.Faction != null && !s.Faction.IsPlayer && Find.WorldReachability.CanReach(caravan, s.Tile)).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(caravan.Tile, s.Tile)).ThenBy(s => s.ID).FirstOrDefault() ?? throw new Exception("no settlement the caravan can reach");
    ids["arrivalTarget"] = target.ID;
    AsPlayer(() => caravan.pather.StartPath(target.Tile, new QaArrivalAction(target, 42, "qa"), true, true));   // a mod's world order
    return "path to " + target.Label + " with a QA arrival action";
   } },
   Verify = () => { var a = Caravan()?.pather.ArrivalAction as QaArrivalAction; return (a != null && a.Number == 42 && a.Text == "qa" && a.Target?.ID == ids["arrivalTarget"], "action=" + Caravan()?.pather.ArrivalAction?.GetType().Name + " number=" + a?.Number + " target=" + a?.Target?.ID); },
   State = () => { var a = Caravan()?.pather.ArrivalAction as QaArrivalAction; return a == null ? "-" : a.Number + "/" + a.Text + "/" + a.Target?.ID; },
  });

  f.Add(new Feature {
   Name = "f-shuttle-launch", Need = "Odyssey", Setup = "shuttle-launch",
   Steps = new Func<string>[] { () => {
    var shuttle = (Building_PassengerShuttle)(T("shuttleLaunch") ?? throw new Exception("no shuttle"));
    var tile = new PlanetTile(ids["shuttleTile"], Map.Tile.Layer);
    var ready = shuttle.LaunchableComp.CanLaunch(null);
    if (!ready.Accepted) throw new Exception("shuttle cannot launch: " + ready.Reason);
    shuttle.LaunchableComp.TryLaunch(tile, new TransportersArrivalAction_FormCaravan("MessageShuttleArrived"));
    return "ordered launch to " + tile + ", shuttle still local=" + shuttle.Spawned;
   } },
   Verify = () => (ShuttleTrip() != "-", ShuttleTrip()),
   State = ShuttleTrip,
   VerifyFor = 35f,
  });
  f.Add(new Feature {
   Name = "f-caravan-camp", Need = "Odyssey", Setup = "caravan-camp",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan");
    var button = (Command_Action)SettleInEmptyTileUtility.SetupCamp(caravan);
    if (button.Disabled) throw new Exception(button.disabledReason);
    button.action();
    return "requested camp at " + caravan.Tile;
   } },
   Verify = () => (CampState() != "-", CampState()),
   State = CampState,
   VerifyFor = 45f,
  });

  // What the audit of the four expansions found (docs/DLC-AUDIT-2026-12-22.md).
  f.Add(new Feature {
   Name = "f-confirm-box", Setup = "confirm-box",
   Steps = new Func<string>[] { () => {
    var box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().FirstOrDefault(w => w.text.ToString() == "QA confirm") ?? throw new Exception("the player who asked does not see the window");
    AsPlayer(() => box.buttonAAction());
    box.Close(false);
    return "answered yes, done locally=" + shared.Contains("confirmed");
   } },
   Verify = () => (shared.Contains("confirmed"), "confirmed=" + shared.Contains("confirmed")),
   State = () => shared.Contains("confirmed") + "/window:" + Find.WindowStack.Windows.OfType<Dialog_MessageBox>().Any(w => w.text.ToString() == "QA confirm"),
  });
  f.Add(new Feature {
   Name = "f-caravan-settle", Setup = "caravan-settle",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan");
    AsPlayer(() => SettleInEmptyTileUtility.Settle(caravan));   // the settle button after its confirmation
    return "requested a settlement at " + caravan.Tile;
   } },
   Verify = () => (SettleState() != "-", SettleState()),
   State = SettleState,
   VerifyFor = 60f,
  });

  f.Add(new Feature {
   Name = "f-xenogerm", Need = "Biotech", Setup = "xenogerm",
   Steps = new Func<string>[] { () => {
    var germ = T("xenogerm") as Xenogerm ?? throw new Exception("no xenogerm: " + Err("xenogerm"));
    AsPlayer(() => germ.SetTargetPawn(P("xenoPatient")));   // the pawn picked in the implant window
    return "asked for " + Id(germ);
   }, () => {
    var box = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault(w => w.buttonAAction != null) ?? throw new Exception("no confirmation window");
    AsPlayer(() => box.buttonAAction());
    box.Close(false);
    return "confirmed";
   } },
   Verify = () => (XenogermBill() == "bill+germ", XenogermBill()),
   State = XenogermBill,
  });
  f.Add(new Feature {
   Name = "f-growth-no-trait", Need = "Biotech", Setup = "child",
   Steps = new Func<string>[] { () => {
    var letter = Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_GrowthMoment>().LastOrDefault() ?? throw new Exception("no growth letter: " + Err("child"));
    ids["noTraitLetter"] = letter.ID;
    AsPlayer(() => letter.MakeChoices(new List<SkillDef>(), ChoiceLetter_GrowthMoment.NoTrait));
    return "chose no trait";
   } },
   Verify = () => { var letter = EditAddress.Resolve("letter:" + ids["noTraitLetter"]) as ChoiceLetter_GrowthMoment; return (letter != null && letter.choiceMade, "choiceMade=" + letter?.choiceMade); },
   State = () => string.Join(",", Find.LetterStack.LettersListForReading.Concat(Find.Archive.ArchivablesListForReading.OfType<Letter>()).OfType<ChoiceLetter_GrowthMoment>().OrderBy(l => l.ID).Select(l => l.ID + ":" + l.choiceMade)),
  });
  f.Add(new Feature {
   Name = "f-pregnancy-approach", Need = "Biotech",
   Steps = new Func<string>[] { () => {
    var pair = Couple();
    AsPlayer(() => pair[0].relations.SetPregnancyApproach(pair[1], PregnancyApproach.TryForBaby));   // the social tab's menu
    return Id(pair[0]) + " and " + Id(pair[1]);
   } },
   Verify = () => (ApproachState() == "TryForBaby", ApproachState()),
   State = ApproachState,
  });

  f.Add(new Feature {
   Name = "f-caravan-merge", Setup = "caravan-pair",
   Steps = new Func<string>[] { () => {
    var pair = new[] { "mergeA", "mergeB" }.Select(k => CaravanOf(P(k)) ?? throw new Exception("no caravan: " + Err("caravan-pair"))).ToList();
    Find.WorldSelector.ClearSelection();
    foreach (var c in pair) Find.WorldSelector.Select(c, false);
    AsPlayer(CaravanMergeUtility.TryMergeSelectedCaravans);   // the merge button
    return "merge " + pair[0].ID + " and " + pair[1].ID;
   } },
   Verify = () => (MergeState().StartsWith("together", StringComparison.Ordinal), MergeState()),
   State = MergeState,
  });
  f.Add(new Feature {
   Name = "f-outfit-stand-drop", Need = "Odyssey", Setup = "outfit-stand",
   Steps = new Func<string>[] { () => {
    var stand = T("outfitStand") as Building_OutfitStand ?? throw new Exception("no outfit stand: " + Err("outfit-stand"));
    AsPlayer(() => stand.TryDrop(T("outfitItem"), stand.Position, ThingPlaceMode.Near, 1, out _));   // the tab's eject button
    return "eject " + Id(T("outfitItem"));
   } },
   Verify = () => (T("outfitItem")?.Spawned == true, OutfitState()),
   State = OutfitState,
  });
  f.Add(new Feature {
   Name = "f-entity-platform", Need = "Anomaly", Setup = "entity-platform",
   Steps = new Func<string>[] { () => {
    var platform = T("holdPlatform") ?? throw new Exception("no platform: " + Err("entity-platform"));
    AsPlayer(() => SharedCalls.HoldEntity(P("holdCarrier"), P("holdEntity"), false, null, platform));   // the platform picked after the right-click order
    return "carry " + Id(P("holdEntity")) + " to " + Id(platform);
   } },
   Verify = () => (HoldState().StartsWith("target", StringComparison.Ordinal) || HoldState() == "held", HoldState()),
   State = HoldState,
  });
  f.Add(new Feature {
   Name = "f-atmospheric-heater", Need = "Anomaly", Setup = "atmospheric-heater",
   Steps = new Func<string>[] { () => {
    var heater = T("heater") ?? throw new Exception("no heater: " + Err("atmospheric-heater"));
    var buttons = heater.GetGizmos().Where(g => g.GetType().Name == "Command_GroupedTempChange").ToList();
    AsPlayer(() => buttons.Last().ProcessGroupInput(new Event { type = EventType.MouseDown }, new List<Gizmo> { buttons.Last() }));   // the +10 button
    return "warmer, local target " + HeaterState();
   } },
   Verify = () => (HeaterState() == "30", HeaterState()),
   State = HeaterState,
  });

  // What the 0.78.0 code audit found unsynchronized.
  f.Add(new Feature {
   Name = "f-mech-draft", Need = "Biotech", Setup = "mech",
   Steps = new Func<string>[] { () => {
    var mech = P("mech") ?? throw new Exception("no mech: " + Err("mech"));
    AsPlayer(() => mech.drafter.Drafted = true);   // the draft button
    return "draft " + Id(mech) + " (locally " + mech.Drafted + ")";
   } },
   Verify = () => { var m = P("mech"); return (m != null && m.Drafted, "drafted=" + m?.Drafted); },
   State = () => P("mech")?.Drafted.ToString() ?? "-",
  });
  f.Add(new Feature {
   Name = "f-ghoul-draft", Need = "Anomaly", Setup = "ghoul",
   Steps = new Func<string>[] { () => {
    var ghoul = P("ghoul") ?? throw new Exception("no ghoul: " + Err("ghoul"));
    AsPlayer(() => ghoul.drafter.Drafted = true);
    return "draft " + Id(ghoul) + " (locally " + ghoul.Drafted + ")";
   } },
   Verify = () => { var g = P("ghoul"); return (g != null && g.Drafted, "drafted=" + g?.Drafted); },
   State = () => P("ghoul")?.Drafted.ToString() ?? "-",
  });
  f.Add(new Feature {
   Name = "f-banish", Setup = "banish",
   Steps = new Func<string>[] { () => {
    var p = P("banished") ?? throw new Exception("no pawn: " + Err("banish"));
    AsPlayer(() => PawnBanishUtility.Banish(p));   // what the confirmation runs
    return "banish " + Id(p) + " (locally faction " + p.Faction?.loadID + ")";
   } },
   Verify = () => { var p = P("banished"); return (p != null && p.Faction != Faction.OfPlayer, "faction=" + p?.Faction?.loadID); },
   State = () => { var p = P("banished"); return p == null ? "-" : (p.Faction?.loadID ?? -1).ToString(CultureInfo.InvariantCulture); },
  });
  f.Add(new Feature {
   Name = "f-pawn-marks", Need = "Royalty", Setup = "banish",
   Steps = new Func<string>[] { () => {
    var p = P("banished") ?? throw new Exception("no pawn: " + Err("banish"));
    var scope = EditWatch.Begin(p.guilt, p.psychicEntropy);   // the character card and the psyfocus gizmo record these
    p.guilt.awaitingExecution = true;
    p.psychicEntropy.limitEntropyAmount = false;
    EditWatch.End(scope);
    return "marks (locally " + p.guilt.awaitingExecution + "/" + p.psychicEntropy.limitEntropyAmount + ")";
   } },
   // The execution mark is taken back by the game itself on a pawn that is not guilty: the setup makes it guilty.
   Verify = () => { var p = P("banished"); return (p != null && p.guilt.awaitingExecution && !p.psychicEntropy.limitEntropyAmount, "execution=" + p?.guilt.awaitingExecution + " limit=" + p?.psychicEntropy.limitEntropyAmount); },
   State = () => { var p = P("banished"); return p == null ? "-" : p.guilt.awaitingExecution + "/" + p.psychicEntropy.limitEntropyAmount; },
  });
  f.Add(new Feature {
   Name = "f-caravan-abandon", Setup = "caravan-goods",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan: " + Err("caravan-goods"));
    var steel = T("caravanSteel") ?? throw new Exception("no steel");
    CaravanAbandonOrBanishUtility.TryAbandonOrBanishViaInterface(steel, caravan);
    var dialog = Find.WindowStack.Windows.OfType<Dialog_MessageBox>().LastOrDefault() ?? throw new Exception("no confirmation");
    AsPlayer(() => dialog.buttonAAction());
    dialog.Close(false);
    return "abandon steel (locally gone " + steel.Destroyed + ")";
   } },
   Verify = () => (Caravan() != null && T("caravanSteel") == null, "steel=" + Id(T("caravanSteel"))),
   State = () => Caravan() is Caravan c ? string.Join(",", CaravanInventoryUtility.AllInventoryItems(c).Select(t => t.thingIDNumber + "x" + t.stackCount).OrderBy(t => t, StringComparer.Ordinal)) : "-",
  });
  f.Add(new Feature {
   Name = "f-caravan-gear", Setup = "caravan-goods",
   Steps = new Func<string>[] { () => {
    var caravan = Caravan() ?? throw new Exception("no caravan: " + Err("caravan-goods"));
    var pawn = P("caravanPawn")!;
    var gun = T("caravanGun") ?? throw new Exception("no gun");
    var selected = Find.WorldSelector.SelectedObjects;
    var saved = selected.ToList();
    selected.Clear(); selected.Add(caravan);
    try {
     var tab = new WITab_Caravan_Gear();
     AccessTools.Field(typeof(WITab_Caravan_Gear), "draggedItem").SetValue(tab, gun);
     AsPlayer(() => Call(tab, "TryEquipDraggedItem", pawn));   // the dragged weapon is dropped on the pawn
    } finally { selected.Clear(); selected.AddRange(saved); }
    return "equip (locally " + Id(pawn.equipment.Primary) + ")";
   } },
   Verify = () => { var p = P("caravanPawn"); return (p?.equipment.Primary != null && p.equipment.Primary.thingIDNumber == ids["caravanGun"], "primary=" + Id(p?.equipment.Primary)); },
   State = () => Id(P("caravanPawn")?.equipment.Primary),
  });

  if (ModSupport.Active("kazepsi.irbm")) f.Add(new Feature {
   Name = "f-irbm-assembly", Setup = "irbm-assembly",
   Steps = new Func<string>[] { () => {
    var assembler = MissileAssembler() ?? throw new Exception("no IRBM assembler");
    var method = AccessTools.Method(assembler.GetType(), "StartAssembly");
    var parameters = method.GetParameters();
    var body = GenDefDatabase.GetDefSilentFail(parameters[0].ParameterType, "IRBM_LGM_25C");
    var warhead = GenDefDatabase.GetDefSilentFail(parameters[1].ParameterType, "IRBM_Warhead_Strategic_Standard");
    if (body == null || warhead == null) throw new Exception("IRBM recipe missing");
    AsPlayer(() => method.Invoke(assembler, new object[] { body, warhead, 1 }));
    if (MissileAssemblyState() != "-") throw new Exception("assembly started locally before the batch");
    return "queued IRBM assembly";
   } },
   Verify = () => (MissileAssemblyState() != "-", MissileAssemblyState()),
   State = MissileAssemblyState,
  });

  // Group C (protocol 42) -----------------------------------------------------------------------
  f.Add(new Feature {
   Name = "f-chat",
   Steps = new Func<string>[] { () => { CoopChat.Send("qa hello " + Find.TickManager.TicksGame); return "chat sent"; } },
   Verify = () => { var last = CoopChat.History.LastOrDefault(); return (last.text != null && last.text.StartsWith("qa hello", StringComparison.Ordinal), "last=" + last.author + ": " + last.text); },
   State = () => { QaDialogs.Shot("session"); var last = CoopChat.History.LastOrDefault(); return last.text == null ? "-" : last.author + ":" + last.text; },
  });
  f.Add(new Feature {
   // A trade ship and a trade beacon with steel; the trade window opens inside the shared simulation (as
   // when a negotiator reaches the comms console). Every peer shows it; each takes a screenshot.
   Name = "f-trade", Setup = "trade",
   Verify = () => (Find.WindowStack.WindowOfType<Dialog_Trade>() != null && SharedTrade.IsShared, "window=" + (Find.WindowStack.WindowOfType<Dialog_Trade>() != null) + " shared=" + SharedTrade.IsShared + " owner=" + SharedTrade.OwnerName),
   State = () => { QaDialogs.Shot("trade"); return "window=" + (Find.WindowStack.WindowOfType<Dialog_Trade>() != null) + " shared=" + SharedTrade.IsShared; },
  });
  f.Add(new Feature {
   Name = "f-ping",
   Steps = new Func<string>[] { () => { var cell = FirstColonist.Position; ids["pingX"] = cell.x; ids["pingZ"] = cell.z; CoopChat.SendPing(Map, cell); return "ping at " + cell; } },
   Verify = () => (CoopChat.LastPing.EndsWith("@" + new IntVec3(ids["pingX"], 0, ids["pingZ"]), StringComparison.Ordinal), "last=" + CoopChat.LastPing),
   State = () => CoopChat.LastPing,
  });
  f.Add(new Feature {
   Name = "f-eyedropper", Setup = "shelf",
   Steps = new Func<string>[] { () => {
    var shelf = T("shelf") ?? throw new Exception("no shelf: " + Err("shelf"));
    var dropper = new Designator_Eyedropper(c => { }, "QA eyedropper", "QA eyedropper");
    Session.CommandStatus = "";
    AsPlayer(() => { try { if (dropper.CanDesignateThing(shelf).Accepted) dropper.DesignateThing(shelf); else dropper.DesignateSingleCell(shelf.Position); } catch (Exception e) { Log.Message("[RimCoop QA CMD] eyedropper itself: " + e.Message); } });   // the build tool's colour eyedropper
    ids["dropperRefused"] = Session.CommandStatus.Contains("not synchronized") ? 1 : 0;
    return "eyedropper used on " + Id(shelf) + ", status '" + Session.CommandStatus + "'";
   } },
   Verify = () => (ids.TryGetValue("dropperRefused", out int r) && r == 0, "refused=" + (ids.TryGetValue("dropperRefused", out int rr) ? rr : -1)),
  });
  f.Add(new Feature {
   Name = "f-light-color", Setup = "lamp",
   Steps = new Func<string>[] { () => {
    var glower = T("lamp")?.TryGetComp<CompGlower>() ?? throw new Exception("no lamp: " + Err("lamp"));
    AsPlayer(() => glower.GlowColor = new ColorInt(30, 200, 90, 0));   // the lamp's colour picker
    return "glow colour set";
   } },
   Verify = () => { var g = T("lamp")?.TryGetComp<CompGlower>(); return (g != null && g.GlowColor.r == 30 && g.GlowColor.g == 200 && g.GlowColor.b == 90, "color=" + g?.GlowColor); },
   State = () => T("lamp")?.TryGetComp<CompGlower>()?.GlowColor.ToString() ?? "-",
  });
  f.Add(new Feature {
   Name = "f-area-color", Setup = "area",
   Steps = new Func<string>[] { () => {
    var area = Map.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(a => a.ID == ids["area"]) ?? throw new Exception("no area: " + Err("area"));
    AsPlayer(() => area.SetColor(new Color(0.2f, 0.7f, 0.4f)));   // the area colour picker
    return "area colour set";
   } },
   Verify = () => { var a = Map.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(x => x.ID == ids["area"]); return (a != null && Mathf.Abs(a.Color.g - 0.7f) < 0.01f, "color=" + a?.Color); },
   State = () => Map.areaManager.AllAreas.OfType<Area_Allowed>().FirstOrDefault(x => x.ID == ids["area"])?.Color.ToString() ?? "-",
  });
  f.Add(new Feature {
   Name = "f-reward-prefs",
   Steps = new Func<string>[] { () => {
    var faction = Find.FactionManager.AllFactionsListForReading.Where(x => !x.IsPlayer && !x.Hidden).OrderBy(x => x.loadID).FirstOrDefault() ?? throw new Exception("no faction");
    ids["rewardFaction"] = faction.loadID; ids["rewardWanted"] = faction.allowGoodwillRewards ? 0 : 1;
    AsPlayer(() => {   // the reward preferences window's checkbox, recorded like the window
     var scope = EditWatch.Begin(faction);
     faction.allowGoodwillRewards = !faction.allowGoodwillRewards;
     EditWatch.End(scope);
    });
    return "goodwill rewards of " + faction.Name + " -> " + (ids["rewardWanted"] == 1);
   } },
   Verify = () => { var fa = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.loadID == ids["rewardFaction"]); return (fa != null && fa.allowGoodwillRewards == (ids["rewardWanted"] == 1), "allow=" + fa?.allowGoodwillRewards); },
   State = () => string.Join(",", Find.FactionManager.AllFactionsListForReading.OrderBy(x => x.loadID).Select(x => x.loadID + "=" + x.allowGoodwillRewards + "/" + x.allowRoyalFavorRewards)),
  });
  f.Add(new Feature {
   Name = "f-styling", Need = "Ideology",
   Steps = new Func<string>[] { () => {
    var p = FirstColonist;
    var hair = DefDatabase<HairDef>.AllDefsListForReading.Where(h => h != p.story.hairDef).OrderBy(h => h.defName).First();
    ids["styler"] = p.thingIDNumber; ids["hair"] = DefDatabase<HairDef>.AllDefsListForReading.IndexOf(hair);
    AsPlayer(() => p.style.SetupNextLookChangeData(hair, p.style.beardDef, p.style.FaceTattoo, p.style.BodyTattoo, new Color(0.3f, 0.2f, 0.1f)));   // the styling station's accept
    var apparel = p.apparel?.WornApparel.FirstOrDefault(a => a.TryGetComp<CompColorable>() != null);
    if (apparel != null) { ids["dyed"] = apparel.thingIDNumber; AsPlayer(() => apparel.DesiredColor = new Color(0.9f, 0.1f, 0.1f)); }
    return "next hair " + hair.defName + (apparel != null ? ", dye " + Id(apparel) : "");
   } },
   Verify = () => {
    var p = P("styler"); var want = DefDatabase<HairDef>.AllDefsListForReading.ElementAtOrDefault(ids["hair"]);
    var dyed = ids.TryGetValue("dyed", out int d) ? EditAddress.FindThing(d) as Apparel : null;
    bool dyeOk = !ids.ContainsKey("dyed") || dyed?.DesiredColor is Color c && Mathf.Abs(c.r - 0.9f) < 0.01f;
    return (p != null && p.style.nextHairDef == want && dyeOk, "next=" + p?.style.nextHairDef?.defName + " want=" + want?.defName + " dye=" + dyed?.DesiredColor);
   },
   // Both peers read the same pawn and garment (the step's ids exist only on the guest, which runs the steps).
   State = () => { var p = FirstColonist; var dyed = p.apparel?.WornApparel.FirstOrDefault(a => a.TryGetComp<CompColorable>() != null); return (p?.style.nextHairDef?.defName ?? "-") + "/" + p?.style.nextHairColor + "/" + dyed?.DesiredColor; },
  });
  f.Add(new Feature {
   Name = "f-mech-color", Need = "Biotech",
   Steps = new Func<string>[] { () => { AsPlayer(() => Faction.OfPlayer.AllegianceColor = new Color(0.25f, 0.5f, 0.75f)); return "mech colour set"; } },
   Verify = () => (Mathf.Abs(Faction.OfPlayer.AllegianceColor.g - 0.5f) < 0.01f, "color=" + Faction.OfPlayer.AllegianceColor),
   State = () => Faction.OfPlayer.AllegianceColor.ToString(),
  });
  f.Add(new Feature {
   Name = "f-building-style", Need = "Ideology",
   Steps = new Func<string>[] { () => {
    var chosen = Find.IdeoManager.selectedStyleCategories;
    var add = DefDatabase<StyleCategoryDef>.AllDefsListForReading.Where(d => !chosen.Contains(d)).OrderBy(d => d.defName).FirstOrDefault() ?? throw new Exception("no style category");
    ids["style"] = DefDatabase<StyleCategoryDef>.AllDefsListForReading.IndexOf(add);
    AsPlayer(() => chosen.Add(add));   // the architect's style menu (watched like the game's other windows)
    return "style " + add.defName + " added";
   } },
   Verify = () => { var want = DefDatabase<StyleCategoryDef>.AllDefsListForReading.ElementAtOrDefault(ids["style"]); return (want != null && Find.IdeoManager.selectedStyleCategories.Contains(want), "selected=" + string.Join(",", Find.IdeoManager.selectedStyleCategories.Select(d => d.defName))); },
   State = () => string.Join(",", Find.IdeoManager.selectedStyleCategories.Select(d => d.defName)),
  });
  f.Add(new Feature {
   Name = "f-host-only-window",
   Steps = new Func<string>[] { () => {
    Session.CommandStatus = "";
    var w = new Dialog_ChooseNewWanderers();
    AsPlayer(() => Find.WindowStack.Add(w));   // a guest opening a host-only window
    ids["hostOnlyOpen"] = Find.WindowStack.IsOpen(w) ? 1 : 0;
    if (Find.WindowStack.IsOpen(w)) w.Close(false);
    return "opened=" + ids["hostOnlyOpen"] + " status '" + Session.CommandStatus + "'";
   } },
   Verify = () => (ids["hostOnlyOpen"] == 0 && Session.CommandStatus.StartsWith("Only the host", StringComparison.Ordinal), "open=" + ids["hostOnlyOpen"] + " status=" + Session.CommandStatus),
  });
  // Allow Tool (qa/run.sh --features --allowtool): only when the mod is active in the test games.
  if (ModSupport.Active("UnlimitedHugs.AllowTool")) f.AddRange(AllowToolFeatures());
  return f;
 }

 // ---- Allow Tool ----------------------------------------------------------------------------
 static Designator AtArchitect(string type) =>
  DefDatabase<DesignationCategoryDef>.AllDefsListForReading.SelectMany(c => c.AllResolvedDesignators).FirstOrDefault(d => d.GetType().FullName == "AllowTool." + type)
  ?? throw new Exception("Allow Tool designator " + type + " is not in the architect menu");
 static List<Thing> AtItems() => new[] { "at0", "at1", "at2" }.Select(T).Where(t => t != null).Select(t => t!).ToList();
 static string Ids(IEnumerable<int> set) => string.Join(",", set.OrderBy(x => x));

 static IEnumerable<Feature> AllowToolFeatures() {
  // Dragging an Allow Tool thing tool: the mod collects the things in its own dragged area.
  yield return new Feature {
   Name = "f-at-drag", Setup = "at",
   Steps = new Func<string>[] { () => {
    var items = AtItems();
    if (items.Count != 3) throw new Exception("no Allow Tool test items: " + Err("at"));
    var designator = AtArchitect("Designator_HaulUrgently");
    var dragger = AccessTools.Property(designator.GetType(), "Dragger").GetValue(designator);
    var area = AccessTools.Property(dragger.GetType(), "SelectedArea");
    var rect = CellRect.FromLimits(items.Select(t => t.Position).Aggregate((a, b) => new IntVec3(Math.Min(a.x, b.x), 0, Math.Min(a.z, b.z))), items.Select(t => t.Position).Aggregate((a, b) => new IntVec3(Math.Max(a.x, b.x), 0, Math.Max(a.z, b.z))));
    area.GetSetMethod(true).Invoke(dragger, new object[] { rect });
    try { AsPlayer(() => designator.DesignateMultiCell(new List<IntVec3>())); }
    finally { area.GetSetMethod(true).Invoke(dragger, new object[] { CellRect.Empty }); }
    return "dragged haul urgently over " + rect;
   } },
   Verify = () => { var want = AtItems().Select(t => t.thingIDNumber).ToList(); return (want.Count == 3 && want.All(QaAllowTool.Urgent.Contains), "designated=" + Ids(QaAllowTool.Urgent) + " want=" + Ids(want)); },
   State = () => Ids(QaAllowTool.Urgent),
  };
  // A right-click menu action of an order button: "forbid everything visible" with this player's view.
  yield return new Feature {
   Name = "f-at-context",
   Steps = new Func<string>[] { () => {
    var items = AtItems();
    if (items.Count > 0) Find.CameraDriver.JumpToCurrentMapLoc(items[0].Position);
    var designator = AtArchitect("Designator_Forbid");
    var entry = Activator.CreateInstance(AccessTools.TypeByName("AllowTool.Context.MenuEntry_ForbidVisible"), true);
    AsPlayer(() => Call(entry, "ActivateAndHandleResult", designator));   // the menu option's action
    return "forbid visible";
   } },
   Verify = () => (QaAllowTool.Forbidden.Count > 0, "forbidden=" + QaAllowTool.Forbidden.Count),
   State = () => Ids(QaAllowTool.Forbidden),
  };
  // "Allow all" acts on the whole map as soon as the tool is selected.
  yield return new Feature {
   Name = "f-at-allowall",
   Steps = new Func<string>[] { () => {
    var designator = AtArchitect("Designator_AllowAll");
    AsPlayer(() => designator.Selected());
    return "allow all";
   } },
   Verify = () => { var forbidden = AtItems().Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer)).Select(t => t.thingIDNumber).ToList(); return (QaAllowTool.AllowAllRuns > 0 && forbidden.Count == 0, "runs=" + QaAllowTool.AllowAllRuns + " stillForbidden=" + Ids(forbidden)); },
   State = () => QaAllowTool.AllowAllRuns + "/" + Ids(AtItems().Where(t => t.Spawned && t.IsForbidden(Faction.OfPlayer)).Select(t => t.thingIDNumber)),
  };
  // Strip mining commits its grid from the mod's update loop.
  yield return new Feature {
   Name = "f-at-stripmine",
   Steps = new Func<string>[] { () => {
    var cells = AtMineCells();
    if (cells.Count == 0) throw new Exception("no rock cells for strip mining: " + Err("at"));
    var tool = Activator.CreateInstance(AccessTools.TypeByName("AllowTool.Designator_StripMine"));
    AsPlayer(() => Call(tool, "DesignateCells", cells.AsEnumerable()));
    return "strip mine " + cells.Count + " cells";
   } },
   Verify = () => { var cells = AtMineCells(); var missing = cells.Where(c => Map.designationManager.DesignationAt(c, DesignationDefOf.Mine) == null && c.GetFirstMineable(Map) != null).ToList(); return (cells.Count > 0 && missing.Count == 0, "cells=" + cells.Count + " missing=" + string.Join(" ", missing)); },
   State = () => string.Join(",", AtMineCells().Select(c => c + (Map.designationManager.DesignationAt(c, DesignationDefOf.Mine) != null ? "M" : "-"))),
  };
  // Party hunting options in the hunt button's right-click menu change shared world settings.
  yield return new Feature {
   Name = "f-at-hunt",
   Steps = new Func<string>[] { () => {
    QaAllowTool.HuntBefore = QaAllowTool.HuntFlags();
    var command = Activator.CreateInstance(AccessTools.TypeByName("AllowTool.Command_PartyHunt"), FirstColonist);
    var options = ((IEnumerable<FloatMenuOption>)AccessTools.PropertyGetter(command.GetType(), "RightClickFloatMenuOptions").Invoke(command, null)).ToList();
    AsPlayer(() => { options[0].action(); options[2].action(); });   // finish off downed, unforbid drops
    return "hunt options from " + QaAllowTool.HuntBefore;
   } },
   Verify = () => { string now = QaAllowTool.HuntFlags(), before = QaAllowTool.HuntBefore; bool ok = before.Length == 3 && now.Length == 3 && now[0] != before[0] && now[1] == before[1] && now[2] != before[2]; return (ok, "before=" + before + " now=" + now); },
   State = () => QaAllowTool.HuntFlags(),
  };
 }

 static List<IntVec3> AtMineCells() => new[] { "atMine0", "atMine1", "atMine2", "atMine3" }.Where(ids.ContainsKey).Select(k => Map.cellIndices.IndexToCell(ids[k])).ToList();

 static string HelpDiag() {
  try {
   var utils = AccessTools.TypeByName("HelpMeBuild.Utils")!;
   var comp = Def("ComponentIndustrial");
   var craftable = AccessTools.Method(utils, "IsCraftable").Invoke(null, new object[] { comp });
   var table = AccessTools.Method(utils, "FindClosestOnMap").Invoke(null, new object[] { Map, Def("FabricationBench"), Map.Center }) as Thing;
   var recipes = DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.products.Any(x => x.thingDef == comp)).Select(r => r.defName + ":" + r.AvailableNow + ":" + string.Join("+", r.researchPrerequisites?.Select(x => x.defName + (x.IsFinished ? "+" : "-")) ?? new string[0]));
   return "; craftable=" + craftable + " table=" + (table == null ? "none" : Id(table)) + " recipes=" + string.Join(",", recipes);
  } catch (Exception e) { return "; diag failed: " + e.Message; }
 }
 static IEnumerable<Building_WorkTable> AllTables() => Map.listerThings.AllThings.OfType<Building_WorkTable>().OrderBy(t => t.thingIDNumber);
 static int TableBills() => AllTables().Sum(t => t.billStack.Count);
 static string Err(string setup) => setupErrors.TryGetValue(setup, out var e) ? e : "setup did not run";
 static int BillId(Bill b) => (int)AccessTools.Field(typeof(Bill), "loadID").GetValue(b);
 static string Bills(Building_WorkTable? t) => t == null ? "-" : string.Join(",", t.billStack.Bills.Select(b => b.recipe.defName + "#" + BillId(b) + (b is Bill_Production bp ? ":" + bp.targetCount + ":" + bp.ingredientSearchRadius.ToString("R", CultureInfo.InvariantCulture) : "")));
 static string MedicalBills() => string.Join(";", Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).Select(p => Id(p) + "=" + string.Join(",", p.BillStack.Bills.Select(b => b.recipe.defName + "@" + ((b as Bill_Medical)?.Part == null ? "-" : p.RaceProps.body.AllParts.IndexOf(((Bill_Medical)b).Part).ToString(CultureInfo.InvariantCulture))))));
 static ThingComp? MissileAssembler() => (T("irbmSilo") as ThingWithComps)?.AllComps
  .FirstOrDefault(comp => comp.GetType().FullName == "IRBM.CompMissileAssembler");

 static string MissileAssemblyState() {
  var assembler = MissileAssembler();
  if (assembler == null) return "-";
  var body = AccessTools.Field(assembler.GetType(), "assemblingBody").GetValue(assembler) as Def;
  return body == null ? "-" : body.defName + "/" + AccessTools.Field(assembler.GetType(), "batchCount").GetValue(assembler);
 }

 static string ShuttleTrip() {
  var caravan = Find.WorldObjects.Caravans.FirstOrDefault(candidate =>
   candidate.PawnsListForReading.Any(pawn => pawn.thingIDNumber == ids["shuttlePassenger"]));
  return caravan == null ? "-" : caravan.ID + "@" + caravan.Tile;
 }

 static string CampState() {
  var camp = Find.Maps.FirstOrDefault(map => map.Tile.tileId == ids["campTile"] && map.Parent.def == WorldObjectDefOf.Camp);
  if (camp == null || camp.mapPawns.FreeColonistsSpawned.Count == 0 || Caravan() != null) return "-";
  return camp.uniqueID + "@" + camp.Tile + " pawns=" + camp.mapPawns.FreeColonistsSpawned.Count;
 }

 static string XenogermBill() {
  var bill = P("xenoPatient")?.BillStack.Bills.OfType<Bill_Medical>().FirstOrDefault(b => b.recipe == RecipeDefOf.ImplantXenogerm);
  return bill == null ? "-" : bill.xenogerm != null && bill.xenogerm == T("xenogerm") ? "bill+germ" : "bill without germ";
 }

 static Pawn[] Couple() => Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).Take(2).ToArray();
 static string ApproachState() { var pair = Couple(); return pair[0].relations.GetPregnancyApproachForPartner(pair[1]).ToString(); }

 static Caravan? CaravanOf(Pawn? p) => p == null ? null : Find.WorldObjects.Caravans.FirstOrDefault(c => c.PawnsListForReading.Contains(p));
 static string MergeState() { Caravan? a = CaravanOf(P("mergeA")), b = CaravanOf(P("mergeB")); return a == null || b == null ? "-" : (a == b ? "together " : "apart ") + a.ID + "/" + b.ID; }
 // Who holds the roles: a reform must not take them away. Known only to the player who reforms.
 static string? holders;
 static string Holders(Ideo ideo) => string.Join(",", ideo.PreceptsListForReading.OfType<Precept_Role>().SelectMany(r => r.ChosenPawns()).Where(p => p != null).Select(p => p.thingIDNumber));
 static string HoldState() {
  var entity = P("holdEntity");
  if (entity == null) return "-";
  if (entity.ParentHolder is Building_HoldingPlatform) return "held";
  var target = entity.TryGetComp<CompHoldingPlatformTarget>()?.targetHolder;
  return target == null ? "none" : "target " + target.thingIDNumber + "/" + P("holdCarrier")?.CurJobDef?.defName;
 }
 static string HeaterState() => T("heater")?.TryGetComp<Comp_AtmosphericHeater>()?.TargetTemperature.ToString("0", CultureInfo.InvariantCulture) ?? "-";
 static string OutfitState() { var t = T("outfitItem"); return t == null ? "-" : t.Spawned + "@" + t.PositionHeld + " forbidden=" + (t.Spawned && t.IsForbidden(Faction.OfPlayer)); }

 static string SettleState() {
  var home = Find.Maps.FirstOrDefault(map => map.Tile.tileId == ids["campTile"] && map.Parent is Settlement { Faction: { IsPlayer: true } });
  if (home == null || home.mapPawns.FreeColonistsSpawned.Count == 0 || Caravan() != null) return "-";
  return home.uniqueID + "@" + home.Tile + " pawns=" + home.mapPawns.FreeColonistsSpawned.Count;
 }

 static Caravan? Caravan() { var p = P("caravanPawn"); return p == null ? null : Find.WorldObjects.Caravans.FirstOrDefault(c => c.PawnsListForReading.Contains(p)); }

 static IntVec3 FreeCell(IntVec3 near, int w, int h, float radius, float minDistance) {
  foreach (var c in GenRadial.RadialCellsAround(near, radius, true)) {
   if (c.DistanceTo(near) < minDistance) continue;
   bool ok = true;
   for (int x = -1; x <= w && ok; x++) for (int z = -1; z <= h && ok; z++) { var cc = c + new IntVec3(x, 0, z); if (!cc.InBounds(Map) || !cc.Standable(Map) || cc.GetFirstItem(Map) != null || cc.GetFirstPawn(Map) != null || cc.GetFirstBuilding(Map) != null || cc.GetThingList(Map).Any(t => t is Blueprint || t is RimWorld.Frame)) ok = false; }
   if (ok) return c;
  }
  throw new Exception("no free cell near " + near);
 }

 // ---- QA buttons on the QA bed (Building_Bed.GetGizmos postfix below) ----
 internal static void QaSelectionButton() => SelectedSeen = string.Join(",", Find.Selector.SelectedObjects.OfType<Thing>().Select(t => t.thingIDNumber).OrderBy(x => x));
 internal static void QaWorldButton() => Find.WorldTargeter.BeginTargeting(QaWorldChosen, true);
 static bool QaWorldChosen(GlobalTargetInfo target) {
  var options = new List<FloatMenuOption> {
   new FloatMenuOption("QA world A", () => Faction.OfPlayer.Name = "QA world option 0"),
   new FloatMenuOption("QA world B", () => Faction.OfPlayer.Name = "QA world option 1"),
  };
  Find.WindowStack.Add(new FloatMenu(options));
  return true;
 }

 // ---- setup commands (inside the shared simulation, on every peer) ----
 /// <param name="issuer">The player who sent the setup command; the setups run on nobody's behalf unless they need one.</param>
 internal static string? Command(string what, string? issuer) {
  try {
   var before = new Dictionary<string, int>(ids);
   string? error = Setup(what, issuer);
   foreach (var e in ids) if (!before.TryGetValue(e.Key, out int v) || v != e.Value) shared.Add(e.Key);
   if (error != null) setupErrors[what] = error; else setupErrors.Remove(what);
   Log.Message("[RimCoop QA DECISION] feature setup " + what + ": " + (error ?? "ok"));
   // Compared between host and guest like the results: what the setup made and the counters after it.
   Log.Message("[RimCoop QA FSTATE] setup:" + what + " " + string.Join(",", ids.Where(e => shared.Contains(e.Key)).OrderBy(e => e.Key, StringComparer.Ordinal).Select(e => e.Key + "=" + e.Value)) + " ids=" + Counters());
   return error;
  } catch (Exception e) {
   setupErrors[what] = e.GetType().Name + ": " + e.Message;
   Log.Warning("[RimCoop QA DECISION] feature setup " + what + " failed: " + e);
   return "QA setup failed";
  }
 }

 static Pawn FirstColonist => Map.mapPawns.FreeColonistsSpawned.OrderBy(p => p.thingIDNumber).First();

 static string ForbidState(bool both) => string.Join(",", (both ? new[] { "itemA", "itemB" } : new[] { "itemA" }).Select(k => T(k) is Thing t ? t.IsForbidden(Faction.OfPlayer).ToString() : "-"));
 static string LinkState() {
  var a = (T("shelfA") as IStorageGroupMember)?.Group; var b = (T("shelfB") as IStorageGroupMember)?.Group;
  return a != null && ReferenceEquals(a, b) ? "linked:" + a.MemberCount : "apart";
 }

 static Thing SpawnNear(ThingDef def, ThingDef? stuff, IntVec3 near, Faction? faction) {
  var thing = ThingMaker.MakeThing(def, def.MadeFromStuff ? stuff ?? GenStuff.DefaultStuffFor(def) : null);
  if (faction != null && def.CanHaveFaction) thing.SetFaction(faction);
  var size = def.size;
  var cell = FreeCell(near, size.x, size.z, 20f, 2f);
  return GenSpawn.Spawn(thing, cell, Map, Rot4.North);
 }

 /// <summary>The nearest tile where the game lets a caravan settle: not next to the colony or another settlement.</summary>
 static PlanetTile SettleTile(PlanetTile home) {
  var seen = new HashSet<PlanetTile> { home };
  var ring = new List<PlanetTile> { home };
  var near = new List<PlanetTile>();
  for (int distance = 1; distance <= 12; distance++) {
   var next = new List<PlanetTile>();
   foreach (var from in ring) {
    Find.WorldGrid.GetTileNeighbors(from, near);
    foreach (var tile in near) if (seen.Add(tile)) next.Add(tile);
   }
   foreach (var tile in next.OrderBy(t => t.tileId))
    if (!Find.World.Impassable(tile) && !Find.WorldObjects.AnyWorldObjectAt(tile) && TileFinder.IsValidTileForNewSettlement(tile)) return tile;
   ring = next;
  }
  return PlanetTile.Invalid;
 }

 static bool CanPilot(Pawn pawn) => !StatDefOf.PilotingAbility.Worker.IsDisabledFor(pawn) && pawn.GetStatValue(StatDefOf.PilotingAbility) > 0.1f;

 static Pawn NewPawn(PawnKindDef kind, Faction faction, float? age = null, DevelopmentalStage stage = DevelopmentalStage.Adult) {
  var request = new PawnGenerationRequest(kind, faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, fixedBiologicalAge: age, fixedChronologicalAge: age, developmentalStages: stage);
  return PawnGenerator.GeneratePawn(request);
 }

 static ThingDef Def(string name) => DefDatabase<ThingDef>.GetNamedSilentFail(name) ?? throw new Exception("no ThingDef " + name);

 static string? Setup(string what, string? issuer) {
  var map = Map;
  var near = FirstColonist.Position;
  switch (what) {
   case "prisoner": {
    // A member of another faction when the world has one, otherwise a factionless stranger (like a wild man).
    var faction = Find.FactionManager.AllFactionsListForReading.Where(x => !x.IsPlayer && x.def.humanlikeFaction && x.def.basicMemberKind != null).OrderBy(x => x.loadID).FirstOrDefault();
    var p = faction == null ? NewPawn(PawnKindDefOf.Colonist, null!) : NewPawn(faction.def.basicMemberKind, faction);
    GenSpawn.Spawn(p, FreeCell(near, 1, 1, 15f, 3f), map);
    p.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
    ids["prisoner"] = p.thingIDNumber;
    return null;
   }
   case "animal": {
    var kind = new[] { "Husky", "LabradorRetriever", "Wolf_Timber", "Muffalo" }.Select(n => DefDatabase<PawnKindDef>.GetNamedSilentFail(n)).FirstOrDefault(k => k != null)
     ?? DefDatabase<PawnKindDef>.AllDefsListForReading.Where(k => k.RaceProps.Animal).OrderBy(k => k.defName).First();
    var a = NewPawn(kind, Faction.OfPlayer);
    GenSpawn.Spawn(a, FreeCell(near, 1, 1, 15f, 2f), map);
    // The animals tab offers a master only to an animal that has learned obedience.
    a.training.Train(TrainableDefOf.Obedience, null, true);
    ids["animal"] = a.thingIDNumber;
    return null;
   }
   case "ritualspot": ids["ritualspot"] = SpawnNear(Def("RitualSpot"), null, near, Faction.OfPlayer).thingIDNumber; return null;
   case "psyspot": {
    ids["psyspot"] = SpawnNear(Def("PsychicRitualSpot"), null, near, Faction.OfPlayer).thingIDNumber;
    var invoker = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(invoker, FreeCell(near, 1, 1, 15f, 2f), Map);
    ids["psyInvoker"] = invoker.thingIDNumber;
    // The rituals cost bioferrite (blood rain 70), and the game refuses to begin one without it.
    for (int i = 0; i < 2; i++) {
     var bioferrite = SpawnNear(ThingDefOf.Bioferrite, null, near, null);
     bioferrite.stackCount = bioferrite.def.stackLimit;
     bioferrite.SetForbidden(false, false);
    }
    return null;
   }
   case "gauranlen": {
    var tree = (Plant)ThingMaker.MakeThing(Def("Plant_TreeGauranlen"));
    tree.Growth = 1f;
    ids["gauranlen"] = GenSpawn.Spawn(tree, FreeCell(near, 1, 1, 20f, 4f), map).thingIDNumber;
    return null;
   }
   case "child": {
    var child = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer, 10f, DevelopmentalStage.Child);
    GenSpawn.Spawn(child, FreeCell(near, 1, 1, 15f, 2f), map);
    ids["child"] = child.thingIDNumber;
    var letter = (ChoiceLetter_GrowthMoment)LetterMaker.MakeLetter(LetterDefOf.ChildBirthday);
    letter.Label = "QA growth moment";
    letter.ConfigureGrowthLetter(child, 3, 3, 1, new List<string>(), child.Name);
    Find.LetterStack.ReceiveLetter(letter);
    return null;
   }
   case "geneassembler": {
    ids["assembler"] = SpawnNear(Def("GeneAssembler"), null, near, Faction.OfPlayer).thingIDNumber;
    var pack = (Genepack)ThingMaker.MakeThing(Def("Genepack"));
    pack.Initialize(new List<GeneDef> { DefDatabase<GeneDef>.AllDefsListForReading.Where(g => g.biostatArc == 0 && g.canGenerateInGeneSet).OrderBy(g => g.defName).First() });
    // The assembler only keeps working with genepacks stored in a linked gene bank next to it.
    var assembler = T("assembler")!;
    var bank = ThingMaker.MakeThing(Def("GeneBank"));
    bank.SetFaction(Faction.OfPlayer);
    GenSpawn.Spawn(bank, FreeCell(assembler.Position, 1, 1, 6f, 3f), map);
    var container = bank.TryGetComp<CompGenepackContainer>() ?? throw new Exception("gene bank has no container");
    container.innerContainer.TryAdd(pack);
    ids["genebank"] = bank.thingIDNumber;
    ids["genepack"] = pack.thingIDNumber;
    return null;
   }
   case "permit": {
    var empire = Faction.OfEmpire ?? throw new Exception("no Empire faction");
    var all = DefDatabase<RoyalTitlePermitDef>.AllDefsListForReading;
    var permit = all.Where(x => x.Worker is RoyalTitlePermitWorker_DropResources && x.minTitle != null).OrderBy(x => x.defName).FirstOrDefault() ?? throw new Exception("no resource drop permit");
    var p = FirstColonist;
    p.royalty.SetTitle(empire, permit.minTitle, false, false, false);
    p.royalty.AddPermit(permit, empire);
    p.royalty.GainFavor(empire, 100);
    ids["permitPawn"] = p.thingIDNumber; ids["permit"] = all.IndexOf(permit);
    return null;
   }
   case "craftspot": {
    var spot = (Building_WorkTable)SpawnNear(Def("CraftingSpot"), null, near, Faction.OfPlayer);
    ids["craftspot"] = spot.thingIDNumber;
    var recipes = spot.def.AllRecipes.Where(r => r.AvailableNow).OrderBy(r => r.defName).ToList();
    if (recipes.Count == 0) throw new Exception("no recipe at the crafting spot");
    for (int i = 0; i < 3; i++) spot.billStack.AddBill(recipes[i % recipes.Count].MakeNewBill(null));
    return null;
   }
   case "helpbuild": {
    foreach (var stock in map.listerThings.ThingsOfDef(Def("ComponentIndustrial")).ToList()) stock.Destroy();   // so the button has something to order
    foreach (var colonist in map.mapPawns.FreeColonistsSpawned) { var craft = colonist.skills?.GetSkill(SkillDefOf.Crafting); if (craft != null) { craft.Level = 15; craft.passion = Passion.None; } }   // someone can make the components
    foreach (var r in DefDatabase<RecipeDef>.AllDefsListForReading.Where(r => r.products.Any(x => x.thingDef == Def("ComponentIndustrial"))))
     foreach (var need in r.researchPrerequisites ?? new List<ResearchProjectDef>()) if (!need.IsFinished) Find.ResearchManager.FinishProject(need, false, null, false);   // the fabrication bench can make components
    SpawnNear(Def("FabricationBench"), null, near, Faction.OfPlayer);
    var cell = FreeCell(near, 1, 1, 15f, 2f);
    var blueprint = GenConstruct.PlaceBlueprintForBuild(Def("SolarGenerator"), cell, map, Rot4.North, Faction.OfPlayer, null);
    ids["helpBlueprint"] = blueprint.thingIDNumber;
    return null;
   }
   case "gear": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(p, FreeCell(near, 1, 1, 15f, 2f), map);
    ids["gearPawn"] = p.thingIDNumber;
    var steel = ThingMaker.MakeThing(ThingDefOf.Steel); steel.stackCount = 10;
    p.inventory.innerContainer.TryAdd(steel);
    ids["gearItem"] = steel.thingIDNumber;
    var food = ThingMaker.MakeThing(ThingDefOf.MealSurvivalPack);
    p.inventory.innerContainer.TryAdd(food);
    ids["gearFood"] = food.thingIDNumber;
    return null;
   }
   case "seed": {
    var def = DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.GetCompProperties<CompProperties_Plantable>() != null).OrderBy(d => d.defName, StringComparer.Ordinal).FirstOrDefault() ?? throw new Exception("no plantable seed");
    var seed = SpawnNear(def, null, near, null);
    ids["seed"] = seed.thingIDNumber;
    var water = FreeCell(near, 1, 1, 25f, 6f);
    map.terrainGrid.SetTerrain(water, TerrainDefOf.WaterShallow);
    ids["waterX"] = water.x; ids["waterZ"] = water.z;
    return null;
   }
   case "gunner": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(p, FreeCell(near, 1, 1, 15f, 2f), map);
    ids["gunner"] = p.thingIDNumber;
    p.equipment.DestroyAllEquipment();
    var gun = (ThingWithComps)ThingMaker.MakeThing(Def("Gun_Autopistol"));
    p.equipment.AddEquipment(gun);
    p.drafter.Drafted = true;
    return null;
   }
   case "forbid":
    foreach (var key in new[] { "itemA", "itemB" }) {
     var item = SpawnNear(ThingDefOf.Steel, null, near, null);
     item.SetForbidden(false, false);
     ids[key] = item.thingIDNumber;
    }
    return null;
   case "xenogerm": {
    var germ = (Xenogerm)ThingMaker.MakeThing(ThingDefOf.Xenogerm);
    germ.Initialize(new List<Genepack>(), "QA xeno", XenotypeIconDefOf.Basic);
    GenSpawn.Spawn(germ, FreeCell(near, 1, 1, 15f, 2f), map);
    ids["xenogerm"] = germ.thingIDNumber;
    var patient = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(patient, FreeCell(near, 1, 1, 15f, 2f), map);
    ids["xenoPatient"] = patient.thingIDNumber;
    return null;
   }
   case "caravan-pair":
    foreach (var key in new[] { "mergeA", "mergeB" }) {
     var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
     ids[key] = p.thingIDNumber;
     CaravanMaker.MakeCaravan(new List<Pawn> { p }, Faction.OfPlayer, map.Tile, true);
    }
    return null;
   case "outfit-stand": {
    var stand = (Building_OutfitStand)SpawnNear(DefDatabase<ThingDef>.AllDefsListForReading.Where(d => d.thingClass == typeof(Building_OutfitStand)).OrderBy(d => d.defName, StringComparer.Ordinal).First(), ThingDefOf.WoodLog, near, Faction.OfPlayer);
    var shirt = ThingMaker.MakeThing(Def("Apparel_BasicShirt"), ThingDefOf.Cloth);
    ids["outfitStand"] = stand.thingIDNumber; ids["outfitItem"] = shirt.thingIDNumber;
    return ((ISearchableContents)stand).SearchableContents.TryAdd(shirt) ? null : "the stand did not take the shirt";
   }
   case "atmospheric-heater":
    ids["heater"] = SpawnNear(ThingDefOf.AtmosphericHeater, null, near, Faction.OfPlayer).thingIDNumber;
    return null;
   case "entity-platform": {
    ids["holdPlatform"] = SpawnNear(Def("HoldingPlatform"), null, near, Faction.OfPlayer).thingIDNumber;
    var carrier = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(carrier, FreeCell(near, 1, 1, 15f, 2f), map);
    var entity = NewPawn(PawnKindDefOf.Sightstealer, Faction.OfEntities);
    GenSpawn.Spawn(entity, FreeCell(near, 1, 1, 15f, 2f), map);
    entity.health.AddHediff(HediffDefOf.Anesthetic);
    ids["holdCarrier"] = carrier.thingIDNumber; ids["holdEntity"] = entity.thingIDNumber;
    return entity.Downed ? null : "the entity is not down";
   }
   case "confirm-box":
    // A window that a player's own order opens belongs to that player (QaDialogs.Apply puts the scope back afterwards).
    Session.CurrentCommandScope = issuer;
    Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("QA confirm", () => shared.Add("confirmed")));
    return null;
   case "shelves":
    foreach (var key in new[] { "shelfA", "shelfB" }) ids[key] = SpawnNear(Def("Shelf"), ThingDefOf.WoodLog, near, Faction.OfPlayer).thingIDNumber;
    return null;
   case "shelf": ids["shelf"] = SpawnNear(Def("Shelf"), ThingDefOf.WoodLog, near, Faction.OfPlayer).thingIDNumber; return null;
   case "caravan": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    ids["caravanPawn"] = p.thingIDNumber;
    CaravanMaker.MakeCaravan(new List<Pawn> { p }, Faction.OfPlayer, map.Tile, true);
    return null;
   }
   case "caravan-goods": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    for (int attempt = 0; p.WorkTagIsDisabled(WorkTags.Violent) || !p.health.capacities.CapableOf(PawnCapacityDefOf.Manipulation); attempt++) {
     if (attempt == 10) return "no generated colonist can fight";
     p.Discard();
     p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    }
    p.equipment.DestroyAllEquipment();
    ids["caravanPawn"] = p.thingIDNumber;
    CaravanMaker.MakeCaravan(new List<Pawn> { p }, Faction.OfPlayer, map.Tile, true);
    var steel = ThingMaker.MakeThing(ThingDefOf.Steel); steel.stackCount = 10;
    var gun = ThingMaker.MakeThing(Def("Gun_Autopistol"));
    p.inventory.innerContainer.TryAdd(steel);
    p.inventory.innerContainer.TryAdd(gun);
    ids["caravanSteel"] = steel.thingIDNumber;
    ids["caravanGun"] = gun.thingIDNumber;
    return null;
   }
   case "banish": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(p, FreeCell(near, 1, 1, 15f, 2f), map);
    p.guilt.Notify_Guilty();
    ids["banished"] = p.thingIDNumber;
    return null;
   }
   case "ghoul": {
    var p = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(p, FreeCell(near, 1, 1, 15f, 2f), map);
    // The turn also gives the others a thought about it while it walks PawnsFinder's shared list. With some random pawns
    // the game rebuilds that list meanwhile and throws. The thought is no part of this check: it is left out here.
    var thought = MutantDefOf.Ghoul.relativeTurnedThought;
    MutantDefOf.Ghoul.relativeTurnedThought = null;
    try { MutantUtility.SetPawnAsMutantInstantly(p, MutantDefOf.Ghoul); }
    finally { MutantDefOf.Ghoul.relativeTurnedThought = thought; }
    ids["ghoul"] = p.thingIDNumber;
    return null;
   }
   case "mech": {
    var boss = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    GenSpawn.Spawn(boss, FreeCell(near, 1, 1, 15f, 2f), map);
    boss.health.AddHediff(HediffDefOf.MechlinkImplant, boss.health.hediffSet.GetBrain());
    var mech = NewPawn(DefDatabase<PawnKindDef>.GetNamed("Mech_Lifter"), Faction.OfPlayer);
    GenSpawn.Spawn(mech, FreeCell(near, 1, 1, 15f, 2f), map);
    boss.relations.AddDirectRelation(PawnRelationDefOf.Overseer, mech);
    ids["mech"] = mech.thingIDNumber;
    var can = MechanitorUtility.CanDraftMech(mech);
    return can.Accepted ? null : "the mech cannot be drafted: " + can.Reason;
   }
   case "irbm-assembly":
    ids["irbmSilo"] = SpawnNear(Def("IRBM_MissileSilo_Medium"), null, near, Faction.OfPlayer).thingIDNumber;
    return null;
   case "caravan-settle": {
    var tile = SettleTile(map.Tile);
    if (!tile.Valid) return "no tile for a new settlement near the colony";
    var settler = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    ids["campTile"] = tile.tileId;
    ids["caravanPawn"] = settler.thingIDNumber;
    CaravanMaker.MakeCaravan(new List<Pawn> { settler }, Faction.OfPlayer, tile, true);
    return null;
   }
   case "shuttle-launch":
   case "caravan-camp": {
    var neighbors = new List<PlanetTile>();
    Find.WorldGrid.GetTileNeighbors(map.Tile, neighbors);
    var destination = neighbors.Where(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t) &&
     SettleInEmptyTileUtility.CanCreateMapAt(t)).OrderBy(t => t.tileId).ToList();
    if (destination.Count == 0) return "no neighboring tile for the trip";
    var tile = destination[0];
    // The game launches a passenger shuttle only with a pilot aboard (CompShuttle.HasPilot).
    Pawn passenger = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    for (int attempt = 0; what == "shuttle-launch" && !CanPilot(passenger); attempt++) {
     if (attempt == 10) return "no generated colonist can pilot the shuttle";
     passenger.Discard();
     passenger = NewPawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
    }
    if (what == "caravan-camp") {
     ids["campTile"] = tile.tileId;
     ids["caravanPawn"] = passenger.thingIDNumber;
     CaravanMaker.MakeCaravan(new List<Pawn> { passenger }, Faction.OfPlayer, tile, true);
     return null;
    }
    var shuttle = (Building_PassengerShuttle)SpawnNear(Def("PassengerShuttle"), null, near, Faction.OfPlayer);
    ids["shuttleTile"] = tile.tileId;
    ids["shuttlePassenger"] = passenger.thingIDNumber;
    ids["shuttleLaunch"] = shuttle.thingIDNumber;
    foreach (var cell in shuttle.OccupiedRect()) map.roofGrid.SetRoof(cell, null);
    shuttle.RefuelableComp.Refuel(shuttle.MaxFuelLevel);
    shuttle.TransporterComp.innerContainer.TryAdd(passenger);
    TransporterUtility.InitiateLoading(new[] { shuttle.TransporterComp });
    return null;
   }
   case "trade": {
    var kind = DefDatabase<TraderKindDef>.AllDefsListForReading.Where(k => k.orbital).OrderBy(k => k.defName).First();
    var ship = new TradeShip(kind);
    map.passingShipManager.AddShip(ship);
    ship.GenerateThings();   // as IncidentWorker_OrbitalTraderArrival does
    var beacon = (Building_OrbitalTradeBeacon)SpawnNear(Def("OrbitalTradeBeacon"), null, near, Faction.OfPlayer);
    // The colony's goods must lie on the beacon's trade cells.
    var cells = beacon.TradeableCells.Where(c => c != beacon.Position && c.Standable(map) && c.GetFirstItem(map) == null && c.GetFirstPawn(map) == null).OrderBy(c => c.x * 1000 + c.z).Take(2).ToList();
    if (cells.Count < 2) return "no free cells by the trade beacon";
    var steel = ThingMaker.MakeThing(ThingDefOf.Steel); steel.stackCount = 75;
    GenSpawn.Spawn(steel, cells[0], map);
    var silver = ThingMaker.MakeThing(ThingDefOf.Silver); silver.stackCount = 500;
    GenSpawn.Spawn(silver, cells[1], map);
    Find.WindowStack.Add(new Dialog_Trade(FirstColonist, ship));
    return null;
   }
   case "lamp": ids["lamp"] = SpawnNear(Def("StandingLamp"), null, near, Faction.OfPlayer).thingIDNumber; return null;
   case "area": { if (!map.areaManager.TryMakeNewAllowed(out Area_Allowed area)) return "no area slot"; ids["area"] = area.ID; return null; }
   case "undraft": { var g = P("gunner"); if (g?.drafter != null) g.drafter.Drafted = false; return null; }
   case "at": {
    // Three forbidden steel stacks next to each other, and four natural rock cells for strip mining.
    var cell = FreeCell(near, 3, 1, 20f, 3f);
    for (int i = 0; i < 3; i++) {
     var steel = ThingMaker.MakeThing(ThingDefOf.Steel); steel.stackCount = 5;
     GenSpawn.Spawn(steel, cell + new IntVec3(i, 0, 0), map);
     steel.SetForbidden(true, false);
     ids["at" + i] = steel.thingIDNumber;
    }
    int n = 0;
    foreach (var c in map.AllCells.OrderBy(c => c.DistanceToSquared(near)).ThenBy(c => c.x).ThenBy(c => c.z)) {
     var rock = c.GetFirstMineable(map);
     if (rock == null || !rock.def.mineable || map.designationManager.DesignationAt(c, DesignationDefOf.Mine) != null) continue;
     ids["atMine" + n] = map.cellIndices.CellToIndex(c);
     if (++n == 4) break;
    }
    return n == 0 ? "no mineable rock on the map" : null;
   }
   default: return "Unknown QA feature setup " + what;
  }
 }

 /// <summary>"fstate:&lt;name&gt;": every peer writes the same description of the result.</summary>
 internal static string? State(string name) {
  var feature = All.FirstOrDefault(x => x.Name == name);
  string text;
  try { text = feature?.State?.Invoke() ?? "-"; } catch (Exception e) { text = "error " + e.GetType().Name; }
  Log.Message("[RimCoop QA FSTATE] " + name + " " + text.Replace('\n', ' ') + " ids=" + Counters());
  return null;
 }

 /// <summary>The shared ID counters (things, bills, jobs...): equal on every peer unless one copy made something the other did not.</summary>
 // Message IDs are left out: each player sees their own notices.
 internal static string Counters() {
  var m = Find.UniqueIDsManager;
  return m == null ? "-" : string.Join(",", typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public).Where(f => f.FieldType == typeof(int) && f.Name != "nextMessageID").OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.Name.Replace("next", "").Replace("ID", "") + "=" + f.GetValue(m)));
 }

 // ---- the driver (guest, real time) ----
 static int index = -1, step;
 static float at, unpausedAt;
 static string phase = "";
 static bool started;

 /// <summary>Called every frame by the probe; true when every test has run.</summary>
 internal static bool Step(float now, Action<string, bool, string> check) {
  if (!started) { started = true; index = 0; phase = "setup"; at = now; Log.Message("[RimCoop QA CMD] feature tour: " + All.Count + " tests"); }
  if (index >= All.Count) return true;
  var f = All[index];
  switch (phase) {
   case "setup":
    if (f.Need.Length > 0 && !Has(f.Need)) { check(f.Name, false, "skipped: needs " + f.Need + " (DLC, or a mod in QA_MODS)"); Next(now); return false; }
    if (f.Setup != null) DialogSync.SubmitQa("feat:" + f.Setup);
    phase = "act"; step = 0; at = now;
    return false;
   case "act":
    if (now - at < (step == 0 ? (f.Setup != null ? 1.5f : 0.3f) : 1.2f)) return false;
    if (step >= f.Steps.Length) { phase = "verify"; at = now; return false; }
    // Like interface code: whatever it takes from the shared ID counters is given back (UiIdCounters).
    var counters = UiIdCounters.Take();
    try { Log.Message("[RimCoop QA CMD] " + f.Name + " step " + (step + 1) + ": " + f.Steps[step]()); }
    catch (Exception e) { Log.Warning("[RimCoop QA] Feature step failed: " + e); check(f.Name, false, "step " + (step + 1) + " failed: " + (e.InnerException ?? e).Message); Next(now); return false; }
    finally { UiIdCounters.Restore(counters); }
    step++; at = now;
    return false;
   case "verify": {
    if (now - at < 0.8f) return false;
    (bool ok, string detail) result;
    try { result = f.Verify(); } catch (Exception e) { result = (false, "check failed: " + e.Message); }
    if (!result.ok && now - at < f.VerifyFor) {
     // A paused clock (a letter or an earlier step paused it) cannot finish a trip or a job: ask for normal speed.
     if (Find.TickManager.CurTimeSpeed == TimeSpeed.Paused && now - unpausedAt > 3f) {
      unpausedAt = now;
      Log.Message("[RimCoop QA CMD] " + f.Name + ": the clock is paused during the check, setting normal speed");
      Session.SendNativeSpeed((int)TimeSpeed.Normal);
     }
     return false;
    }
    check(f.Name, result.ok, result.detail);
    if (f.State != null) DialogSync.SubmitQa("fstate:" + f.Name);
    phase = "state"; at = now;
    return false;
   }
   case "state":
    if (now - at < 1.2f) return false;
    if (f.Name == "f-fire-at-ground") DialogSync.SubmitQa("feat:undraft");
    Next(now);
    return false;
  }
  return false;
 }

 static void Next(float now) { index++; phase = "setup"; at = now; }
}

/// <summary>A placement designator a mod's button makes (no parameterless constructor): it places a bed blueprint.</summary>
internal sealed class QaPlaceDesignator : Designator_Place {
 readonly ThingDef def;
 public QaPlaceDesignator(ThingDef def) { this.def = def; defaultLabel = "QA place"; }
 public override BuildableDef PlacingDef => def;
 public override ThingDef StuffDef => ThingDefOf.WoodLog;
 public override ThingStyleDef? ThingStyleDefForPreview => null;
 public override AcceptanceReport CanDesignateCell(IntVec3 c) => c.InBounds(Map) && GenConstruct.CanPlaceBlueprintAt(def, c, placingRot, Map, false, null, null, ThingDefOf.WoodLog).Accepted;
 public override void DesignateSingleCell(IntVec3 c) => GenConstruct.PlaceBlueprintForBuild(def, c, Map, placingRot, Faction.OfPlayer, ThingDefOf.WoodLog);
}

/// <summary>A mod's caravan arrival action with several fields (rebuilt field by field).</summary>
internal sealed class QaArrivalAction : CaravanArrivalAction {
 public WorldObject? Target; public int Number; public string Text = "";
 QaArrivalAction() { }
 public QaArrivalAction(WorldObject target, int number, string text) { Target = target; Number = number; Text = text; }
 public override string Label => "QA arrival";
 public override string ReportString => "QA arrival";
 public override void Arrived(Caravan caravan) { }
 public override void ExposeData() {
  base.ExposeData();
  Scribe_References.Look(ref Target, "target");
  Scribe_Values.Look(ref Number, "number");
  Scribe_Values.Look(ref Text!, "text");
 }
}

[HarmonyPatch]
static class QaPsychicLordPatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var t in new[] { typeof(PsychicRitualDef) }.Concat(GenTypes.AllSubclasses(typeof(PsychicRitualDef)))) {
   var m = AccessTools.DeclaredMethod(t, nameof(PsychicRitualDef.MakeNewLord), new[] { typeof(PsychicRitualRoleAssignments) });
   if (m != null && !m.IsAbstract) yield return m;
  }
 }
 static void Postfix(PsychicRitualRoleAssignments assignments, Lord __result) {
  if (Session.InSimulation && __result != null) QaFeatures.PsychicLord = string.Join(",", assignments.AllAssignedPawns.Select(p => p.thingIDNumber).OrderBy(x => x));
 }
}

[HarmonyPatch]
static class QaOrderedJobPatch {
 static MethodBase TargetMethod() => AccessTools.GetDeclaredMethods(typeof(Pawn_JobTracker)).First(m => m.Name == "TryTakeOrderedJob" && m.GetParameters().Length > 0 && m.GetParameters()[0].ParameterType == typeof(Job));
 static void Postfix(Pawn_JobTracker __instance, Job __0, bool __result) {
  if (!Session.InSimulation || __0 == null || !__result) return;
  var pawn = AccessTools.Field(typeof(Pawn_JobTracker), "pawn").GetValue(__instance) as Pawn;
  if (pawn != null) QaFeatures.OrderedJobs.Add(pawn.thingIDNumber + ":" + __0.def.defName + ":" + __0.targetA.Cell);
 }
}

[HarmonyPatch(typeof(Building_GeneAssembler), nameof(Building_GeneAssembler.Start))]
static class QaAssemblerStartPatch {
 static void Postfix(List<Genepack> packs, string xenotypeName) { if (Session.InSimulation) QaFeatures.AssemblerStarted = xenotypeName + "/" + (packs?.Count ?? 0) + "/" + string.Join(",", packs?.Select(p => p.thingIDNumber) ?? Enumerable.Empty<int>()); }
}

[HarmonyPatch(typeof(Building_Bed), nameof(Building_Bed.GetGizmos))]
static class QaBedGizmosPatch {
 static IEnumerable<Gizmo> Postfix(IEnumerable<Gizmo> __result, Building_Bed __instance) {
  foreach (var g in __result) yield return g;
  if (__instance.thingIDNumber != QaDialogs.QaBed || QaDialogs.QaBed <= 0) yield break;
  yield return new Command_Action { defaultLabel = "QA selection", action = QaFeatures.QaSelectionButton };
  yield return new Command_Action { defaultLabel = "QA world", action = QaFeatures.QaWorldButton };
  yield return new QaPlaceDesignator(ThingDefOf.Bed);
 }
}
/// <summary>What Allow Tool did inside the shared simulation (recorded the same way on every peer).</summary>
internal static class QaAllowTool {
 internal static readonly HashSet<int> Urgent = new HashSet<int>(), Forbidden = new HashSet<int>();
 internal static int AllowAllRuns;
 internal static string HuntBefore = "";
 internal static string HuntFlags() {
  var controller = AccessTools.Property(AccessTools.TypeByName("AllowTool.AllowToolController"), "Instance").GetValue(null);
  var world = AccessTools.Property(controller.GetType(), "WorldSettings").GetValue(controller);
  var hunt = AccessTools.Property(world.GetType(), "PartyHunt").GetValue(world);
  return string.Concat(new[] { "AutoFinishOff", "HuntDesignatedOnly", "UnforbidDrops" }.Select(n => (bool)AccessTools.Property(hunt.GetType(), n).GetValue(hunt) ? "1" : "0"));
 }
}

[ForMod("UnlimitedHugs.AllowTool")]
[HarmonyPatch]
static class QaAllowToolDesignatePatch {
 static IEnumerable<MethodBase> TargetMethods() {
  foreach (var n in new[] { "AllowTool.Designator_HaulUrgently", "AllowTool.Designator_Forbid" }) yield return AccessTools.Method(AccessTools.TypeByName(n), "DesignateThing");
 }
 static void Postfix(Designator __instance, Thing __0) {
  if (!Session.InSimulation || __0 == null) return;
  (__instance.GetType().Name == "Designator_Forbid" ? QaAllowTool.Forbidden : QaAllowTool.Urgent).Add(__0.thingIDNumber);
 }
}

[ForMod("UnlimitedHugs.AllowTool")]
[HarmonyPatch]
static class QaAllowToolAllowAllPatch {
 static MethodBase? Target() {
  var support = AccessTools.TypeByName("RimCoop.AllowToolSupport");
  if (support == null) return null;
  return AccessTools.Field(support, "AllowAllMethod")?.GetValue(null) as MethodBase;
 }
 static bool Prepare() => Target() != null;
 static MethodBase TargetMethod() => Target()!;
 static void Postfix() { if (Session.InSimulation) QaAllowTool.AllowAllRuns++; }
}
}
#endif
