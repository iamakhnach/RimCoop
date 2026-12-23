using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;

namespace RimCoop {
/// <summary>
/// Choices found by the second reading of the Vanilla Expanded mods: each changed the game on the computer of the
/// player who clicked only.
///  - Skills: choosing an expertise; Empire: giving and taking honors; Classical: senators (bribe, new quest);
///  - Pirates: the warcasket window and the curses of a cursed storyteller; persona weapons: claiming the weapon;
///  - VEF contracts: accepting an offered quest; PipeSystem: the process list and the overclock window;
///  - Psycasts: making a psyring; Insector: deleting a geneline; Gravship: vacuum checkpoints and warning lights;
///  - Generator: downgrading; Insectoids: the kind a hive breeds; MVCF: weapon auto-fire and auto-reload switches;
///  - Alpha Memes: what a funeral ritual makes its grave goods from;
///  - Gravship Expanded: the destination chosen before the launch ritual, known only to the player who chose it;
///  - VEF: the cached body sizes of pawns, refreshed at the same tick on every computer;
///  - mod caches that looking at a pawn filled on one computer only;
///  - VEF: the pregnancy approaches it adds to the game's menu; Empire: inviting a noble from the hierarchy tab;
///  - what mods hang on actions that RimCoop turns into commands: gravtech research, the consequences of a trade,
///    pasting an animal trough's settings, a surgery bill for an android.
/// </summary>
internal static partial class VanillaExpandedWindows {
 static void RegisterPicks() {
  Try("expertise", Expertise);
  Try("honors", Honors);
  Try("senators", Senators);
  Try("warcasket window", Warcasket);
  Try("storyteller curses", Curses);
  Try("persona weapons", PersonaWeapons);
  Try("contract quests", Contracts);
  Try("PipeSystem process list", Processes);
  Try("PipeSystem overclock", Overclock);
  Try("psyring", Psyring);
  Try("geneline deletion", GenelineDeletion);
  Try("vacuum checkpoints", VacuumCheckpoints);
  Try("vacuum warning lights", WarningLights);
  Try("genetron downgrade", Downgrade);
  Try("insectoid hive", () => { if (Named("VFEInsectoids.CompHive") is Type hive) MpApi.MpBridge.SyncMethod(Method(hive, "ChangePawnKind")); });
  Try("weapon switches", WeaponSwitches);
  Try("funeral grave goods", Funerals);
  Try("Gravship launch", GravshipLaunch);
  Try("body size cache", BodySizes);
  Try("caches filled by the interface", InterfaceCaches);
  Try("pregnancy approaches", PregnancyApproaches);
  Try("noble invitation", Invitations);
  Try("gravtech research", Gravtech);
  Try("trade consequences", TradeConsequences);
  Try("trough clipboard", TroughClipboard);
  Try("android surgery bill", AndroidBill);
 }

 static object? Read(object? target, string name) => target == null ? null : AccessTools.Field(target.GetType(), name) is FieldInfo f ? f.GetValue(target) : AccessTools.Property(target.GetType(), name)?.GetValue(target);
 static void Write(object target, string name, object? value) => Field(target.GetType(), name).SetValue(target, value);
 static object? Call(object target, string name, params object?[] args) => Method(target.GetType(), name).Invoke(target, args);
 static object? Component(Type type) => (object?)Current.Game.components.FirstOrDefault(type.IsInstanceOfType) ?? Find.World.components.FirstOrDefault(type.IsInstanceOfType);
 static void Prefix(Type type, string method, string own, Type[]? args = null) => harmony.Patch(Method(type, method, args), prefix: Own(own));

 // ---- Skills Expanded: expertise ----------------------------------------------------------

 static Type? expertiseTrackers;

 static void Expertise() {
  var tracker = Named("VSE.ExpertiseTracker"); if (tracker == null) return;
  expertiseTrackers = Named("VSE.ExpertiseTrackers")!;
  Sync(nameof(ChooseExpertise));
  Prefix(tracker, "AddExpertise", nameof(ExpertisePrefix));
 }

 static bool ExpertisePrefix(object __instance, Def __0) {
  if (!Capturing) return true;
  if (Read(__instance, "Pawn") is Pawn pawn) ChooseExpertise(pawn, __0);
  return false;
 }

 static void ChooseExpertise(Pawn pawn, Def def) {
  if (pawn?.skills == null || def == null) return;
  var tracker = Method(expertiseTrackers!, "Expertise", new[] { typeof(Pawn) }).Invoke(null, new object[] { pawn })!;
  var check = new object?[] { pawn, null };
  if (!(bool)Method(def.GetType(), "CanApplyOn").Invoke(def, check)!) return;
  Call(tracker, "AddExpertise", def);
 }

 // ---- Empire: honors ----------------------------------------------------------------------

 static Type? honorUtility, honorGame;

 static void Honors() {
  honorUtility = Named("VFEEmpire.HonorUtility"); if (honorUtility == null) return;
  honorGame = Named("VFEEmpire.GameComponent_Honors")!;
  Sync(nameof(MoveHonor));
  Prefix(honorUtility, "AddHonor", nameof(GiveHonorPrefix));
  Prefix(honorUtility, "RemoveHonor", nameof(TakeHonorPrefix));
  Prefix(honorUtility, "RemoveAllHonors", nameof(AllHonorsPrefix));
 }

 static bool GiveHonorPrefix(Pawn __0, ILoadReferenceable __1) { if (!Capturing) return true; MoveHonor(__0, __1.GetUniqueLoadID(), 0); return false; }
 static bool TakeHonorPrefix(Pawn __0, ILoadReferenceable __1) { if (!Capturing) return true; MoveHonor(__0, __1.GetUniqueLoadID(), 1); return false; }
 static bool AllHonorsPrefix(Pawn __0) { if (!Capturing) return true; MoveHonor(__0, "", 2); return false; }

 static void MoveHonor(Pawn pawn, string id, int what) {
  if (pawn == null) return;
  if (what == 2) { Method(honorUtility!, "RemoveAllHonors").Invoke(null, new object[] { pawn }); return; }
  var tracker = Method(honorUtility!, "Honors").Invoke(null, new object[] { pawn })!;
  var held = ((IEnumerable)Read(tracker, "AllHonors")!).Cast<ILoadReferenceable>().FirstOrDefault(h => h.GetUniqueLoadID() == id);
  var free = ((IEnumerable)Call(Component(honorGame!)!, "GetAvailableHonors")!).Cast<ILoadReferenceable>().FirstOrDefault(h => h.GetUniqueLoadID() == id);
  // Somebody else may have moved the honor first: give only a free one, take only one the pawn holds.
  if (what == 0 && free != null) {
   var check = new object?[] { pawn, null };
   if (!(bool)Method(free.GetType(), "CanAssignTo", new[] { typeof(Pawn), typeof(string).MakeByRefType() }).Invoke(free, check)!) return;
   Method(honorUtility!, "AddHonor").Invoke(null, new object[] { pawn, free });
  }
  if (what == 1 && held != null) Method(honorUtility!, "RemoveHonor").Invoke(null, new object[] { pawn, held });
 }

 // ---- Classical: senators -----------------------------------------------------------------

 static Type? senatorDialog, senators, senatorQuests;

 static void Senators() {
  senatorDialog = Named("VFEC.Senators.Dialog_SenatorInfo"); if (senatorDialog == null) return;
  senators = Named("VFEC.Senators.WorldComponent_Senators")!;
  senatorQuests = Named("VFEC.Senators.SenatorQuests")!;
  Sync(nameof(Bribe)); Sync(nameof(SenatorQuest)); Sync(nameof(CheckSenators));
  Watch(Method(senatorDialog, "DrawSenatorInfo"), nameof(EnteringWithFirst));
  handlers.Add(SenatorClick);
  Prefix(senators, "CheckInit", nameof(SenatorsPrefix));
 }

 static void EnteringWithFirst(object __instance, object __0) { drawing = __instance; argument = __0; buttons = 0; }

 static bool SenatorsPrefix(WorldComponent __instance) {
  if (!Capturing) return true;
  var known = (IDictionary)Read(__instance, "SenatorInfo")!;
  bool missing = Find.FactionManager.AllFactions.Any(f => !f.Hidden && !f.temporary && !known.Contains(f) && f.def.modExtensions?.Any(e => e.GetType().Name == "FactionExtension_SenatorInfo") == true);
  if (missing) CheckSenators();
  return false;
 }

 static void CheckSenators() { if (Component(senators!) is object all) Call(all, "CheckInit"); }

 static float BribePrice(object all) => 1000f + 0.05f * (int)Read(all, "NumBribes")! * 0.5f
  * Find.WorldObjects.Settlements.Where(s => s.HasMap && s.Map.IsPlayerHome).Sum(s => s.Map.wealthWatcher.WealthTotal);

 static bool SenatorClick(object window, string label, int index) {
  if (window.GetType() != senatorDialog || argument == null || !(Read(argument, "Pawn") is Pawn pawn) || !(Read(window, "Faction") is Faction faction)) return false;
  if (label == "VFEC.UI.ReQuest".Translate().ToString()) { SenatorQuest(faction, pawn); return true; }
  if (label == "VFEC.UI.Bribe".Translate((float)Get(window, "moneyNeeded")!).ToString() && Read(window, "Caravan") is Caravan caravan) { Bribe(caravan, faction, pawn); return true; }
  return false;
 }

 static object? SenatorOf(Faction faction, Pawn pawn) => Component(senators!) is object all ? Call(all, "InfoFor", pawn, faction) : null;

 static void Bribe(Caravan caravan, Faction faction, Pawn senator) {
  var info = SenatorOf(faction, senator);
  if (caravan == null || info == null || (bool)Read(info, "Favored")! || !(bool)Read(info, "CanBribe")!) return;
  var all = Component(senators!)!;
  int price = Mathf.CeilToInt(BribePrice(all));
  if (!CaravanInventoryUtility.HasThings(caravan, ThingDefOf.Silver, price)) { Messages.Message("VFEC.UI.NotEnoughMoney".Translate(), MessageTypeDefOf.RejectInput, false); return; }
  if (Rand.Chance(0.15f)) {
   Messages.Message("VFEC.UI.BribeReject".Translate(senator.Name.ToStringFull), MessageTypeDefOf.RejectInput);
   Write(info, "CanBribe", false);
  } else {
   int remaining = price;
   foreach (var silver in CaravanInventoryUtility.TakeThings(caravan, thing => {
    if (thing.def != ThingDefOf.Silver) return 0;
    int taken = Mathf.Min(remaining, thing.stackCount);
    remaining -= taken;
    return taken;
   })) silver.Destroy();
   Write(all, "NumBribes", (int)Read(all, "NumBribes")! + 1);
   Call(all, "GainFavorOf", senator, faction);
  }
  RefreshSenators(faction);
 }

 static void SenatorQuest(Faction faction, Pawn senator) {
  var info = SenatorOf(faction, senator);
  if (info == null || (bool)Read(info, "Favored")!) return;
  if (Read(info, "Quest") is Quest old && (old.State == QuestState.Ongoing || old.State == QuestState.NotYetAccepted)) return;
  var arguments = new object?[] { senator, null };
  var scripts = Method(senatorQuests!, "GetValidQuestsFrom").Invoke(null, arguments);
  var quest = (Quest?)Method(senatorQuests!, "GenerateQuestFor").Invoke(null, new[] { scripts, arguments[1], info, faction });
  if (quest == null) { if (OwnerRuns) Messages.Message("VFEC.UI.NoQuestsAvailable".Translate(), MessageTypeDefOf.RejectInput, false); return; }
  Write(info, "Quest", quest);
  Find.QuestManager.Add(quest);
  QuestUtility.SendLetterQuestAvailable(quest);
  RefreshSenators(faction);
 }

 /// <summary>The window holds copies of the senators' records.</summary>
 static void RefreshSenators(Faction faction) {
  float price = BribePrice(Component(senators!)!);
  foreach (var window in Find.WindowStack.Windows.Where(w => w.GetType() == senatorDialog && Equals(Read(w, "Faction"), faction))) {
   Write(window, "moneyNeeded", price);
   foreach (var copy in (IEnumerable)Get(window, "senatorInfo")!)
    if (Read(copy, "Pawn") is Pawn pawn && SenatorOf(faction, pawn) is object info)
     foreach (var name in new[] { "Favored", "CanBribe", "Quest" }) Write(copy, name, Read(info, name));
  }
 }

 // ---- Pirates: the warcasket window -------------------------------------------------------

 static Type? warcasket;
 static readonly Dictionary<Pawn, object> caskets = new Dictionary<Pawn, object>();
 static readonly string[] CasketParts = { "armorDef", "shoulderPadsDef", "helmetDef" }, CasketColors = { "colorArmor", "colorShoulderPads", "colorHelmet" };

 static void Warcasket() {
  warcasket = Named("VFEPirates.Buildings.Dialog_WarcasketCustomization"); if (warcasket == null) return;
  Sync(nameof(FinishWarcasket));
  // The job opens the window for everyone; the first answer counts and closes it for all.
  harmony.Patch(AccessTools.GetDeclaredConstructors(warcasket, false).Single(), postfix: Own(nameof(CasketOpened)));
  Prefix(warcasket, "OnAcceptKeyPressed", nameof(CasketAccept));
  Prefix(warcasket, "OnCancelKeyPressed", nameof(CasketCancel));
 }

 static void CasketOpened(object __instance) { if (Get(__instance, "pawn") is Pawn pawn) caskets[pawn] = __instance; }
 static bool CasketAccept(object __instance) => CasketAnswer(__instance, true);
 static bool CasketCancel(object __instance) => CasketAnswer(__instance, false);

 static bool CasketAnswer(object window, bool accept) {
  if (!Capturing) return true;
  var project = Get(window, "project")!;
  var colors = new List<float>();
  foreach (var name in CasketColors) { var c = (Color)Get(project, name)!; colors.AddRange(new[] { c.r, c.g, c.b, c.a }); }
  FinishWarcasket((Pawn)Get(window, "pawn")!, accept, CasketParts.Select(n => (Def)Get(project, n)!).ToList(), colors);
  return false;
 }

 static void FinishWarcasket(Pawn pawn, bool accept, List<Def> parts, List<float> colors) {
  if (pawn == null || !caskets.TryGetValue(pawn, out var window)) return;
  caskets.Remove(pawn);
  CloseAll(warcasket!, w => Get(w, "pawn") == pawn);
  if (accept) {
   var project = Get(window, "project")!;
   float work = 0f;
   for (int i = 0; i < 3; i++) {
    Write(project, CasketParts[i], parts[i]);
    Write(project, CasketColors[i], new Color(colors[i * 4], colors[i * 4 + 1], colors[i * 4 + 2], colors[i * 4 + 3]));
    work += ((BuildableDef)parts[i]).GetStatValueAbstract(StatDefOf.WorkToMake);
   }
   Write(project, "totalWorkAmount", work);
  }
  ((Action)Get(window, accept ? "onAccept" : "onCancel")!)();
 }

 // ---- Pirates: curses ---------------------------------------------------------------------

 static Type? curseManager, curseWorker;

 static void Curses() {
  curseManager = Named("VFEPirates.GameComponent_CurseManager"); if (curseManager == null) return;
  curseWorker = Named("VFEPirates.CurseWorker")!;
  Sync(nameof(SetCurse));
  Prefix(curseManager, "Add", nameof(CurseAdd));
  Prefix(curseManager, "Remove", nameof(CurseRemove));
  // The page switches the curse's patches itself right after: that too happens when the command runs.
  Prefix(curseWorker, "Start", nameof(CurseSwitch));
  Prefix(curseWorker, "Disactivate", nameof(CurseSwitch));
 }

 static bool CurseSwitch() => !Capturing;
 static bool CurseAdd(Def __0) { if (!Capturing) return true; SetCurse(__0, true); return false; }
 static bool CurseRemove(Def __0) { if (!Capturing) return true; SetCurse(__0, false); return false; }

 static void SetCurse(Def def, bool on) {
  if (def == null || !(Component(curseManager!) is object manager)) return;
  if (((IEnumerable)Read(manager, "activeCurseDefs")!).Cast<object>().Contains(def) == on) return;
  Call(manager, on ? "Add" : "Remove", def);
  Call(Read(def, "Worker")!, on ? "Start" : "Disactivate");
 }

 // ---- persona weapons ---------------------------------------------------------------------

 static Type? personaDialog;

 static void PersonaWeapons() {
  personaDialog = Named("VanillaPersonaWeaponsExpanded.Dialog_ChoosePersonaWeapon"); if (personaDialog == null || customComp == null) return;
  Sync(nameof(ClaimPersonaWeapon));
 }

 /// <summary>The confirm button of the persona weapon window (its base is the item customization window).</summary>
 static Action PersonaConfirm(Window window) => () => {
  var weapon = (Thing)Get(window, "currentWeapon")!;
  var comp = ((ThingWithComps)weapon).AllComps.First(c => customComp!.IsInstanceOfType(c));
  var chosen = ((IEnumerable)Read(window, "currentVariants")!).Cast<object>().ToList();
  var picks = Parts(comp).Select(part => {
   var variants = (IList)Get(part, "texVariants")!;
   return variants.IndexOf(chosen.FirstOrDefault(v => variants.Contains(v)));
  }).ToList();
  ClaimPersonaWeapon((Pawn)Read(window, "pawn")!, ((Letter)Get(window, "choiceLetter")!).ID, weapon.def, picks,
   (Def)Get(window, "currentWeaponTrait")!, (Def?)Get(window, "currentPsycast"), (string?)Read(window, "currentName") ?? "");
  window.Close(true);
 };

 static void ClaimPersonaWeapon(Pawn pawn, int letterId, ThingDef def, List<int> picks, Def trait, Def? psycast, string name) {
  var letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.ID == letterId);
  if (pawn == null || pawn.Dead || letter == null || def == null) return;
  var weapon = (ThingWithComps)ThingMaker.MakeThing(def, GenStuff.DefaultStuffFor(def));
  var comp = weapon.AllComps.FirstOrDefault(c => customComp!.IsInstanceOfType(c));
  var link = weapon.GetComp<CompBladelinkWeapon>();
  if (comp == null || link == null) return;
  Call(comp, "TryInit");
  var variants = (IList)Activator.CreateInstance(Field(customComp!, "texVariants").FieldType);
  int i = 0;
  foreach (var part in Parts(comp)) {
   var options = (IList)Get(part, "texVariants")!;
   if (i < picks.Count && picks[i] >= 0 && picks[i] < options.Count) variants.Add(options[picks[i]]);
   i++;
  }
  Field(customComp!, "texVariantsToCustomize").SetValue(comp, variants);
  Call(comp, "Customize");
  var named = weapon.AllComps.FirstOrDefault(c => c.GetType().Name == "CompGeneratedNames");
  if (named != null) Write(named, "name", name);
  link.TraitsListForReading.Clear();
  link.TraitsListForReading.Add((WeaponTraitDef)trait);
  if (psycast != null && AccessTools.Field(comp.GetType(), "ability") is FieldInfo ability) ability.SetValue(comp, psycast);
  var send = AccessTools.Method(personaDialog, "SendWeapon", new[] { typeof(Pawn), typeof(CompBladelinkWeapon), typeof(Thing) }) ?? throw new MissingMethodException("SendWeapon");
  if (!(bool)send.Invoke(null, new object[] { pawn, link, weapon })!) return;
  AccessTools.Method(letter.GetType(), "RemoveAndResolveLetter").Invoke(letter, null);
  CloseAll(personaDialog!, w => ((Letter)Get(w, "choiceLetter")!).ID == letterId);
 }

 // ---- VEF contracts: accepting an offered quest -------------------------------------------

 static Type? questGiver, watcher, contractsWindow;

 static void Contracts() {
  questGiver = Named("VEF.Storyteller.QuestGiverManager"); if (questGiver == null) return;
  watcher = Named("VEF.Storyteller.StorytellerWatcher")!;
  contractsWindow = Named("VEF.Storyteller.Window_Contracts")!;
  Sync(nameof(AcceptContract));
  // The window takes the chosen reward out of the quest before it activates it: both happen in the command.
  Prefix(contractsWindow, "AcceptQuestByInterface", nameof(PreAcceptPrefix));
  Prefix(questGiver, "ActivateQuest", nameof(ActivatePrefix));
 }

 static void PreAcceptPrefix(ref Action? __0) { if (Capturing) __0 = null; }

 static IDictionary QuestGivers() => (IDictionary)Read(Component(watcher!)!, "questGiverManagers")!;

 static bool ActivatePrefix(object __instance, Pawn? __0, object __1) {
  if (!Capturing) return true;
  int choice = Read(__1, "choice") is object picked && Read(__1, "quest_Part_choice") is QuestPart_Choice part ? part.choices.IndexOf((QuestPart_Choice.Choice)picked) : -1;
  foreach (DictionaryEntry giver in QuestGivers())
   if (giver.Value == __instance) AcceptContract((int)giver.Key, ((Quest)Read(__1, "Quest")!).id, choice, __0);
  return false;
 }

 static void AcceptContract(int giver, int quest, int choice, Pawn? accepter) {
  var manager = QuestGivers()[giver]; if (manager == null) return;
  var info = ((IEnumerable)Read(manager, "AvailableQuests")!).Cast<object>().FirstOrDefault(q => ((Quest)Read(q, "Quest")!).id == quest);
  if (info == null) return;
  if (choice >= 0 && Read(info, "quest_Part_choice") is QuestPart_Choice part && choice < part.choices.Count) {
   var picked = part.choices[choice];
   part.Choose(picked);
   Write(info, "choice", picked);
  }
  Call(manager, "ActivateQuest", accepter, info);
 }

 // ---- PipeSystem: the list of processes ---------------------------------------------------

 static Type? process, processStack;
 static bool drawingProcess;
 static readonly ConditionalWeakTable<FloatMenuOption, object> sentOptions = new ConditionalWeakTable<FloatMenuOption, object>();
 static readonly string[] ProcessFields = { "targetCount", "processCount", "repeatMode", "suspended" };

 static void Processes() {
  process = Named("PipeSystem.Process"); if (process == null) return;
  processStack = Named("PipeSystem.ProcessStack")!;
  Sync(nameof(ProcessSettings)); Sync(nameof(ProcessMenu)); Sync(nameof(ProcessRemove)); Sync(nameof(ProcessReorder));
  harmony.Patch(Method(process, "DoInterface"), prefix: Own(nameof(ProcessDrawing)), postfix: Own(nameof(ProcessDrawn)), finalizer: Own(nameof(ProcessLeft)));
  harmony.Patch(AccessTools.PropertyGetter(process, "Options"), postfix: Own(nameof(RepeatOptions)));
  harmony.Patch(AccessTools.PropertyGetter(process, "QualitySelections"), postfix: Own(nameof(QualityOptions)));
  Prefix(process, "ResetProcess", nameof(ProcessResetPrefix));
  Prefix(processStack, "Delete", nameof(ProcessDeletePrefix));
  Prefix(processStack, "Reorder", nameof(ProcessReorderPrefix));
 }

 static ThingComp ProcessorOf(object p) => (ThingComp)Get(p, "advancedProcessor")!;
 static string ProcessId(object p) => ((ILoadReferenceable)p).GetUniqueLoadID();
 static object? ProcessAt(ThingComp comp, string id) => comp == null ? null : ((IEnumerable)Read(Read(comp, "ProcessStack")!, "Processes")!).Cast<object>().FirstOrDefault(p => ProcessId(p) == id);

 static void ProcessDrawing(object __instance, out object?[]? __state) {
  __state = Capturing ? ProcessFields.Select(n => Get(__instance, n)).ToArray() : null;
  drawingProcess = Capturing;
 }

 static void ProcessLeft() => drawingProcess = false;

 static void ProcessDrawn(object __instance, object?[]? __state) {
  if (__state == null) return;
  var after = ProcessFields.Select(n => Get(__instance, n)).ToArray();
  if (after.SequenceEqual(__state)) return;
  for (int i = 0; i < ProcessFields.Length; i++) Write(__instance, ProcessFields[i], __state[i]);
  ProcessSettings(ProcessorOf(__instance), ProcessId(__instance), (int)after[0]!, (int)after[1]!, (Def)after[2]!, (bool)after[3]!);
 }

 static void ProcessSettings(ThingComp comp, string id, int target, int done, Def repeat, bool suspended) {
  if (!(ProcessAt(comp, id) is object p)) return;
  Write(p, "targetCount", target); Write(p, "processCount", done); Write(p, "repeatMode", repeat); Write(p, "suspended", suspended);
  Call(Read(comp, "ProcessStack")!, "Notify_ProcessChange");
 }

 static void RepeatOptions(object __instance, List<FloatMenuOption> __result) => SendOptions(__instance, __result, false);
 static void QualityOptions(object __instance, List<FloatMenuOption> __result) => SendOptions(__instance, __result, true);

 static void SendOptions(object p, List<FloatMenuOption> options, bool quality) {
  for (int i = 0; i < options.Count; i++) {
   var option = options[i];
   if (option.action == null || sentOptions.TryGetValue(option, out _)) continue;
   int index = i; var original = option.action;
   option.action = () => { if (Capturing) ProcessMenu(ProcessorOf(p), ProcessId(p), index, quality); else original(); };
   sentOptions.Add(option, p);
  }
 }

 static void ProcessMenu(ThingComp comp, string id, int index, bool quality) {
  if (!(ProcessAt(comp, id) is object p)) return;
  var options = (List<FloatMenuOption>)Read(p, quality ? "QualitySelections" : "Options")!;
  if (index >= 0 && index < options.Count) options[index].action?.Invoke();
 }

 static bool ProcessResetPrefix() => !(Capturing && drawingProcess);

 static bool ProcessDeletePrefix(object __0) { if (!Capturing) return true; ProcessRemove(ProcessorOf(__0), ProcessId(__0)); return false; }

 static void ProcessRemove(ThingComp comp, string id) {
  if (!(ProcessAt(comp, id) is object p)) return;
  Call(p, "ResetProcess", false);
  Call(Read(comp, "ProcessStack")!, "Delete", p);
 }

 static bool ProcessReorderPrefix(object __0, int __1) { if (!Capturing) return true; ProcessReorder(ProcessorOf(__0), ProcessId(__0), __1); return false; }

 static void ProcessReorder(ThingComp comp, string id, int offset) {
  if (!(ProcessAt(comp, id) is object p)) return;
  var stack = Read(comp, "ProcessStack")!;
  int at = ((IList)Read(stack, "Processes")!).IndexOf(p) + offset;
  if (at >= 0 && at < ((IList)Read(stack, "Processes")!).Count) Call(stack, "Reorder", p, offset);
 }

 // ---- PipeSystem: the overclock window ----------------------------------------------------

 static Type? overclock;
 sealed class Slider { public float? Chosen; public float Real; public bool Drawing; }
 static readonly ConditionalWeakTable<object, Slider> sliders = new ConditionalWeakTable<object, Slider>();

 static void Overclock() {
  overclock = Named("PipeSystem.Window_Overclock"); if (overclock == null) return;
  Sync(nameof(SetOverclock));
  ModWindowWatch.LeaveAlone(overclock);
  harmony.Patch(Method(overclock, "DoWindowContents"), prefix: Own(nameof(OverclockDrawing)), finalizer: Own(nameof(OverclockDrawn)));
  Prefix(overclock, "PostClose", nameof(OverclockClosed));
 }

 // While the window is open the slider's value belongs to it; the building keeps the shared one.
 static void OverclockDrawing(object __instance) {
  if (!Capturing) return;
  var s = sliders.GetOrCreateValue(__instance);
  var building = Get(__instance, "building")!;
  s.Real = (float)Get(building, "overclockMultiplier")!;
  s.Drawing = true;
  if (s.Chosen is float chosen) Write(building, "overclockMultiplier", chosen);
 }

 static void OverclockDrawn(object __instance) {
  if (!sliders.TryGetValue(__instance, out var s) || !s.Drawing) return;
  var building = Get(__instance, "building")!;
  float now = (float)Get(building, "overclockMultiplier")!;
  if (s.Chosen != null || now != s.Real) s.Chosen = now;
  Write(building, "overclockMultiplier", s.Real);
  s.Drawing = false;
 }

 static bool OverclockClosed(object __instance) {
  if (!Capturing) return true;
  if (!sliders.TryGetValue(__instance, out var s)) return false;
  var building = (ThingComp)Get(__instance, "building")!;
  float chosen = s.Drawing ? (float)Get(building, "overclockMultiplier")! : s.Chosen ?? (float)Get(building, "overclockMultiplier")!;
  float real = s.Drawing ? s.Real : (float)Get(building, "overclockMultiplier")!;
  Write(building, "overclockMultiplier", real);
  s.Drawing = false;
  if (chosen != real) SetOverclock(building, chosen);
  return false;
 }

 static void SetOverclock(ThingComp building, float value) {
  if (building == null) return;
  float old = (float)Get(building, "overclockMultiplier")!;
  Write(building, "overclockMultiplier", value);
  if (Read(building, "Process") is object current) Call(current, "Notify_OverclockChange", old);
 }

 // ---- Psycasts: psyring -------------------------------------------------------------------

 static Type? psyringDialog;

 static void Psyring() {
  psyringDialog = Named("VanillaPsycastsExpanded.Technomancer.Dialog_CreatePsyring"); if (psyringDialog == null) return;
  Sync(nameof(MakePsyring));
  Prefix(psyringDialog, "Create", nameof(PsyringPrefix));
 }

 static bool PsyringPrefix(object __instance, Def __0) {
  if (!Capturing) return true;
  MakePsyring((Thing)Get(__instance, "fuel")!, __0);
  return false;
 }

 static void MakePsyring(Thing fuel, Def ability) {
  if (fuel == null || fuel.Destroyed || fuel.MapHeld == null) return;
  // The method needs only the fuel; the window's constructor is for the player's list.
  var window = FormatterServices.GetUninitializedObject(psyringDialog!);
  Write(window, "fuel", fuel);
  Call(window, "Create", ability);
 }

 // ---- Insector: deleting a geneline -------------------------------------------------------

 static void GenelineDeletion() {
  if (genelines == null) return;
  Sync(nameof(DeleteGeneline));
  Prefix(genelines, "DeleteGeneline", nameof(DeleteGenelinePrefix));
 }

 static bool DeleteGenelinePrefix(object __0) { if (!Capturing) return true; DeleteGeneline((int)Get(__0, "id")!); return false; }

 static void DeleteGeneline(int id) {
  var geneline = ((IEnumerable)Get(GenelineManager, "genelines")!).Cast<object>().FirstOrDefault(g => (int)Get(g, "id")! == id);
  if (geneline != null) Method(genelines!, "DeleteGeneline").Invoke(GenelineManager, new[] { geneline });
 }

 // ---- Gravship: checkpoints and warning lights set for everything selected ----------------

 static Type? checkpointDialog, checkpoint, lightDialog, light;

 static void VacuumCheckpoints() {
  checkpointDialog = Named("VanillaGravshipExpanded.Dialog_ConfigureVacuumRequirement"); if (checkpointDialog == null) return;
  checkpoint = Named("VanillaGravshipExpanded.CompVacCheckpoint")!;
  Sync(nameof(SetCheckpoints));
  Prefix(checkpointDialog, "SetSelectedVacCheckpointsTo", nameof(CheckpointPrefix));
 }

 static List<Thing> Selected(Type comp) => Find.Selector.SelectedObjects.OfType<ThingWithComps>().Where(t => t.AllComps.Any(comp.IsInstanceOfType)).Cast<Thing>().ToList();

 static bool CheckpointPrefix(float __0, bool __1) {
  if (!Capturing) return true;
  SetCheckpoints(Selected(checkpoint!).Where(t => t is Building_Door && t.Faction == Faction.OfPlayer).ToList(), Mathf.Clamp01(__0), __1);
  return false;
 }

 static void SetCheckpoints(List<Thing> doors, float resistance, bool allowDrafted) {
  Map? map = null;
  foreach (var door in doors.OfType<ThingWithComps>())
   if (door.AllComps.FirstOrDefault(checkpoint!.IsInstanceOfType) is ThingComp comp) {
    Write(comp, "requiredResistance", resistance); Write(comp, "allowDrafted", allowDrafted);
    map ??= door.Map;
   }
  if (map != null && map.Biome?.inVacuum == true) map.reachability.ClearCache();
 }

 static void WarningLights() {
  lightDialog = Named("VanillaGravshipExpanded2.Dialog_VacuumWarningLight"); if (lightDialog == null) return;
  light = Named("VanillaGravshipExpanded2.CompVacuumWarningLight")!;
  Sync(nameof(SetLights));
  Watch(Method(lightDialog, "DoWindowContents"));
  handlers.Add(LightClick);
 }

 static bool LightClick(object window, string label, int index) {
  if (window.GetType() != lightDialog || label != "OK".Translate().ToString()) return false;
  SetLights(Selected(light!), (float)Get(window, "curValue")!, (bool)Get(window, "evacuatePawns")!, (bool)Get(window, "evacuatePawnsConfigurable")!);
  ((Window)window).Close(true);
  return true;
 }

 static void SetLights(List<Thing> things, float level, bool evacuate, bool configurable) {
  foreach (var thing in things.OfType<ThingWithComps>()) {
   if (!(thing.AllComps.FirstOrDefault(light!.IsInstanceOfType) is ThingComp comp) || Read(comp.props, "visualOnly") is true) continue;
   AccessTools.Property(comp.GetType(), "ConcerningVacuumLevel").SetValue(comp, level);
   if (configurable) AccessTools.Property(comp.GetType(), "EvacuatePawns").SetValue(comp, evacuate);
  }
 }

 // ---- Generator: downgrade ----------------------------------------------------------------

 static Type? downgradeDialog;

 static void Downgrade() {
  downgradeDialog = Named("VanillaQuestsExpandedTheGenerator.Window_Downgrade"); if (downgradeDialog == null) return;
  Sync(nameof(DowngradeGenetron));
  Watch(Method(downgradeDialog, "DoWindowContents"));
  handlers.Add(DowngradeClick);
 }

 static bool DowngradeClick(object window, string label, int index) {
  if (window.GetType() != downgradeDialog || label != "OK".Translate().ToString()) return false;
  var building = (Thing)Get(window, "building")!;
  // In meltdown the window itself tells this player why not.
  if (Read(building, "inMeltdown") is true) return false;
  DowngradeGenetron(building, (ThingDef)Get(window, "newBuilding")!);
  ((Window)window).Close(true);
  return true;
 }

 static void DowngradeGenetron(Thing building, ThingDef def) {
  if (building == null || !building.Spawned || Read(building, "inMeltdown") is true) return;
  var faction = building.Faction;
  GenSpawn.Spawn(ThingMaker.MakeThing(def), building.Position, building.Map).SetFaction(faction);
 }

 // ---- MVCF: the switches drawn on weapon buttons ------------------------------------------

 static Type? managedVerb, reloadPart, pawnVerbs;

 static void WeaponSwitches() {
  managedVerb = Named("MVCF.ManagedVerb"); if (managedVerb == null) return;
  pawnVerbs = Named("MVCF.Utilities.PawnVerbUtility")!;
  Sync(nameof(ToggleVerb)); Sync(nameof(SetAutoReload));
  Prefix(managedVerb, "Toggle", nameof(TogglePrefix));
  if ((reloadPart = Named("MVCF.Reloading.Comps.CommandPart_Reloadable")) != null)
   harmony.Patch(Method(reloadPart, "DrawExtraGUIButtons"), prefix: Own(nameof(ReloadDrawing)), postfix: Own(nameof(ReloadDrawn)));
 }

 static Verb VerbOf(object managed) => (Verb)Get(managed, "Verb")!;

 static object? Managed(Pawn pawn, string verb) {
  var manager = Method(pawnVerbs!, "Manager").Invoke(null, new object[] { pawn, true });
  return manager == null ? null : ((IEnumerable)Read(manager, "ManagedVerbs")!).Cast<object>().FirstOrDefault(m => VerbOf(m).loadID == verb);
 }

 static bool TogglePrefix(object __instance) {
  if (!Capturing) return true;
  var verb = VerbOf(__instance);
  if (verb.CasterPawn is Pawn pawn) ToggleVerb(pawn, verb.loadID, !(bool)Read(__instance, "Enabled")!);
  return false;
 }

 static void ToggleVerb(Pawn pawn, string verb, bool enabled) {
  if (pawn != null && Managed(pawn, verb) is object managed && (bool)Read(managed, "Enabled")! != enabled) Call(managed, "Toggle");
 }

 static void ReloadDrawing(object __instance, out bool? __state) => __state = Capturing ? (bool?)Get(Get(__instance, "Reloadable")!, "AutoReload")! : null;

 static void ReloadDrawn(object __instance, bool? __state) {
  if (__state == null) return;
  var reloadable = Get(__instance, "Reloadable")!;
  bool now = (bool)Get(reloadable, "AutoReload")!;
  if (now == __state) return;
  Write(reloadable, "AutoReload", __state.Value);
  var verb = VerbOf(Get(reloadable, "parent")!);
  if (verb.CasterPawn is Pawn pawn) SetAutoReload(pawn, verb.loadID, now);
 }

 static void SetAutoReload(Pawn pawn, string verb, bool value) {
  if (pawn == null || !(Managed(pawn, verb) is object managed)) return;
  foreach (var comp in ((IEnumerable)Call(managed, "GetComps")!).Cast<object>())
   if (AccessTools.Field(comp.GetType(), "AutoReload") is FieldInfo field) field.SetValue(comp, value);
 }

 // ---- Alpha Memes: what a funeral's grave goods are made of -------------------------------

 static Type? funeral;
 static readonly ConditionalWeakTable<Window, string> funeralSent = new ConditionalWeakTable<Window, string>();

 static void Funerals() {
  funeral = Named("AlphaMemes.RitualBehaviorWorker_FuneralFramework"); if (funeral == null) return;
  Sync(nameof(SetGraveGoods));
  // After the mod's own postfix, which chooses the material in the ritual window of one player.
  harmony.Patch(AccessTools.Method(typeof(Dialog_BeginLordJob), "DoWindowContents"), postfix: new HarmonyMethod(typeof(VanillaExpandedWindows), nameof(GraveGoodsDrawn)) { priority = Priority.Last });
 }

 static void GraveGoodsDrawn(Window __instance) {
  if (!Capturing || !(Read(__instance, "ritual") is Precept_Ritual ritual) || ritual.behavior == null || !funeral!.IsInstanceOfType(ritual.behavior)) return;
  if (!(Get(ritual.behavior, "stuffToUse") is ThingDef stuff)) return;
  int count = (int)Get(ritual.behavior, "stuffCount")!;
  string now = stuff.defName + ":" + count;
  if (funeralSent.TryGetValue(__instance, out var last)) { if (last == now) return; funeralSent.Remove(__instance); }
  funeralSent.Add(__instance, now);
  SetGraveGoods(ritual.ideo.id, ritual.Id, stuff, count);
 }

 static void SetGraveGoods(int ideo, int precept, ThingDef stuff, int count) {
  var ritual = Ritual(ideo, precept);
  if (ritual?.behavior == null) return;
  Write(ritual.behavior, "stuffToUse", stuff);
  Write(ritual.behavior, "stuffCount", count);
 }

 // ---- Gravship Expanded: the destination is chosen before the launch ritual ---------------

 static Type? launchWindow, launchSettle;

 static void GravshipLaunch() {
  launchWindow = Named("VanillaGravshipExpanded.Dialog_BeginRitual_ShowRitualBeginWindow_Patch"); if (launchWindow == null) return;
  launchSettle = Named("VanillaGravshipExpanded.SettlementProximityGoodwillUtility_CheckConfirmSettle_Patch")!;
  Sync(nameof(SetLaunchPlan));
  harmony.Patch(Method(launchSettle, "OnGravshipTileSelected"), postfix: Own(nameof(TileChosen)));
  harmony.Patch(Method(launchWindow, "Prefix"), postfix: Own(nameof(LaunchWindowShown)));
  // RimCoop and the mod both replace what confirming a tile does: here the mod's ritual has to stay.
  harmony.Patch(Method(typeof(SettlementProximityGoodwillUtility), nameof(SettlementProximityGoodwillUtility.CheckConfirmSettle)),
   prefix: new HarmonyMethod(typeof(VanillaExpandedWindows), nameof(RitualAfterTile)) { priority = Priority.Last });
  // With a tile already chosen, the mod's confirmation launches at once: on the host alone, so it becomes a command.
  if (Named("VanillaGravshipExpanded.GravshipUtility_PreLaunchConfirmation_Patch") is Type confirm) Prefix(confirm, "ExecuteGravshipLaunch", nameof(LaunchConfirmed));
  // The mod launches from the ritual's outcome, past the command that usually starts the shared cutscene.
  Prefix(typeof(WorldComponent_GravshipController), "InitiateTakeoff", nameof(TakeoffPrefix));
 }

 static object? LaunchState() => Field(launchWindow!, "state").GetValue(null);

 static void RitualAfterTile(PlanetTile __0, ref Action __1, Building_GravEngine? gravEngine) {
  if (gravEngine == null || !Session.LockstepInputActive || Session.InSimulation || !(LaunchState() is object state)) return;
  var tile = __0;
  __1 = () => Method(launchSettle!, "OnGravshipTileSelected").Invoke(null, new object[] { gravEngine, tile, state });
 }

 static void TileChosen(PlanetTile __1, object __2) {
  if (Capturing && Read(__2, "instance") is Precept_Ritual ritual) SendPlan(ritual, __1, false);
 }

 static void LaunchWindowShown(Precept_Ritual __0) {
  if (!Capturing) return;
  if ((bool)Field(launchWindow!, "IsGravliftLaunch").GetValue(null)!) { SendPlan(__0, (PlanetTile)Field(launchSettle!, "targetTile").GetValue(null)!, true); return; }
  // Only the host chooses the tile: a guest must not keep a launch without one.
  if (GravshipSync.GuestInLockstep && LaunchState() is object state && !((PlanetTile)Read(state, "targetTile")!).Valid)
   Method(launchWindow!, "ClearLaunchState").Invoke(null, null);
 }

 static void SendPlan(Precept_Ritual ritual, PlanetTile tile, bool gravlift) => SetLaunchPlan(ritual.ideo.id, ritual.Id, tile.tileId, tile.Layer.LayerID, gravlift);

 static void SetLaunchPlan(int ideo, int precept, int tileId, int layer, bool gravlift) {
  var ritual = Ritual(ideo, precept);
  if (ritual == null) return;
  var tile = new PlanetTile(tileId, layer);
  Field(launchSettle!, "targetTile").SetValue(null, tile);
  Field(launchWindow!, "IsGravliftLaunch").SetValue(null, gravlift);
  if (gravlift) return;
  var state = LaunchState();
  if (state == null || Read(state, "instance") != ritual) {
   var type = Field(launchWindow!, "state").FieldType;
   state = FormatterServices.GetUninitializedObject(type);
   Write(state, "instance", ritual);
   Field(launchWindow!, "state").SetValue(null, state);
  }
  Write(state, "targetTile", tile);
 }

 static bool LaunchConfirmed(Building_GravEngine __0, PlanetTile __1) {
  if (!Session.LockstepActive) return true;
  // RimCoop's own launch command: the fuel, the trees and the takeoff, on every computer behind the shared cutscene.
  GravshipSync.CaptureLaunch(__0, __1);
  return false;
 }

 static void TakeoffPrefix() { if (Session.InSimulation && !GravshipCutscene.Running) GravshipCutscene.Start("takeoff"); }

 static Precept_Ritual? Ritual(int ideo, int precept) =>
  Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id == ideo)?.PreceptsListForReading.OfType<Precept_Ritual>().FirstOrDefault(p => p.Id == precept);

 // ---- VEF: body sizes ---------------------------------------------------------------------

 static Type? sizeRefresh;

 static void BodySizes() {
  sizeRefresh = Named("VEF.AestheticScaling.CachedPawnDataSlowUpdate"); if (sizeRefresh == null) return;
  Prefix(sizeRefresh, "GameComponentTick", nameof(SizeRefreshPrefix));
 }

 // The mod refreshes one cached pawn every 25 ticks, in the order each computer happened to first draw or meet
 // them. The same pawns in the same order everywhere: a changed size takes effect at the same tick.
 static bool SizeRefreshPrefix() {
  if (!Session.LockstepActive) return true;
  int now = Find.TickManager.TicksGame;
  // Other caches of the mod age by these counters, which otherwise start at a different moment on each computer.
  Field(sizeRefresh!, "Tick").SetValue(null, (uint)now);
  Field(sizeRefresh!, "Tick10").SetValue(null, (uint)now / 10);
  if (now % 25 != 0) return false;
  var pawns = Find.Maps.SelectMany(m => m.mapPawns.AllPawnsSpawned).OrderBy(p => p.thingIDNumber).ToList();
  if (pawns.Count == 0) return false;
  var refresh = Method(Named("VEF.AestheticScaling.PawnDataCache")!, "GetPawnDataCache");
  refresh.Invoke(null, new object[] { pawns[now / 25 % pawns.Count], true, true });
  return false;
 }

 // ---- Caches that the interface must not fill ---------------------------------------------

 // A value looked at on one screen was kept there for a while and used by the simulation: looking now computes
 // the value afresh and leaves the cache as the simulation left it.
 static readonly Dictionary<MethodBase, FieldInfo> interfaceCaches = new Dictionary<MethodBase, FieldInfo>();

 static void InterfaceCaches() {
  foreach (var (typeName, method, field) in new[] {
   ("VanillaSocialInteractionsExpanded.VSIE_Utils", "GetAverageOpinionOf", "averageOpinionOfCache"),
   ("VREAndroids.SocialInteractionUtility_CanInitiateRandomInteraction_Patch", "Postfix", "cachedResults"),
   ("VREAndroids.MentalBreaker_CanDoRandomMentalBreaks_Patch", "Postfix", "cachedResults"),
   ("VPEPuppeteer.MentalBreaker_CanDoRandomMentalBreaks_Patch", "Postfix", "cachedResults") }) {
   var type = Named(typeName); if (type == null) continue;
   var target = Method(type, method);
   interfaceCaches[target] = Field(type, field);
   harmony.Patch(target, prefix: Own(nameof(CacheAside)), finalizer: Own(nameof(CacheBack)));
  }
  var hive = Named("VFEInsectoids.CompMaintenableHive");
  if (hive != null) harmony.Patch(AccessTools.PropertyGetter(hive, "MaintainedByHivenode"), prefix: Own(nameof(HiveCheckAside)), finalizer: Own(nameof(HiveCheckBack)));
 }

 static bool Looking => Session.LockstepActive && !Session.InSimulation;

 static void CacheAside(MethodBase __originalMethod, out object? __state) {
  __state = null;
  if (!Looking) return;
  var field = interfaceCaches[__originalMethod];
  __state = field.GetValue(null);
  field.SetValue(null, Activator.CreateInstance(field.FieldType));
 }

 static void CacheBack(MethodBase __originalMethod, object? __state) {
  if (__state != null) interfaceCaches[__originalMethod].SetValue(null, __state);
 }

 static void HiveCheckAside(object __instance, out (object?, object?)? __state) =>
  __state = Looking ? (Get(__instance, "maintainedByHivenode"), Get(__instance, "ticksSinceLastCheck")) : ((object?, object?)?)null;

 static void HiveCheckBack(object __instance, (object?, object?)? __state) {
  if (__state == null) return;
  Write(__instance, "maintainedByHivenode", __state.Value.Item1);
  Write(__instance, "ticksSinceLastCheck", __state.Value.Item2);
 }

 // ---- VEF: the pregnancy approaches it adds to the game's menu ----------------------------

 static MethodInfo? approachOptions;

 static void PregnancyApproaches() {
  var type = Named("VEF.Genes.VanillaExpandedFramework_SocialCardUtility_DrawPregnancyApproach_Patch") ?? Named("VEF.Pawns.VanillaExpandedFramework_SocialCardUtility_DrawPregnancyApproach_Patch");
  if (type == null) return;
  approachOptions = Method(type, "AddPregnancyApproachOptions");
  Sync(nameof(SetApproach));
  harmony.Patch(approachOptions, prefix: Own(nameof(ApproachesBefore)), postfix: Own(nameof(ApproachesAdded)));
 }

 static void ApproachesBefore(List<FloatMenuOption> __2, out int __state) => __state = __2.Count;

 // The game's own approaches in the same menu are sent by RimCoop; the mod's ones write its own record.
 static void ApproachesAdded(Pawn __0, Pawn __1, List<FloatMenuOption> __2, int __state) {
  for (int i = __state; i < __2.Count; i++) {
   var option = __2[i];
   var original = option.action; if (original == null) continue;
   string label = option.Label;
   option.action = () => { if (Capturing) SetApproach(__1, __0, label); else original(); };
  }
 }

 static void SetApproach(Pawn pawn, Pawn other, string label) {
  if (pawn?.relations == null || other?.relations == null) return;
  var options = new List<FloatMenuOption>();
  approachOptions!.Invoke(null, new object[] { other, pawn, options });
  options.FirstOrDefault(o => o.Label == label)?.action?.Invoke();
 }

 // ---- Empire: inviting a noble ------------------------------------------------------------

 static void Invitations() {
  var tab = Named("VFEEmpire.RoyaltyTabWorker_Hierarchy"); if (tab == null) return;
  Sync(nameof(InviteNoble));
  // The menu entry of one of the player's titled colonists: the callback that makes it.
  var entry = tab.GetNestedTypes(AccessTools.all).Append(tab).SelectMany(t => t.GetMethods(AccessTools.allDeclared))
   .Single(m => m.ReturnType == typeof(FloatMenuOption) && m.GetParameters().Length == 1 && m.GetParameters()[0].ParameterType == typeof(Pawn));
  harmony.Patch(entry, postfix: Own(nameof(InvitationEntry)));
 }

 /// <summary>A value captured by a callback: in it or in one of the closures it sits in.</summary>
 static T? Captured<T>(object? holder, string? name, int depth = 0) {
  if (holder == null || depth > 3) return default;
  var fields = holder.GetType().GetFields(AccessTools.all).Where(f => !f.IsStatic).ToList();
  foreach (var f in fields) if (f.FieldType == typeof(T) && (name == null || f.Name == name)) return (T?)f.GetValue(holder);
  foreach (var f in fields)
   if (f.FieldType.Name.Contains("<>") && Captured<T>(f.GetValue(holder), name, depth + 1) is T found) return found;
  return default;
 }

 static void InvitationEntry(object __instance, Pawn __0, FloatMenuOption __result) {
  var original = __result?.action;
  if (original == null || !(Captured<Pawn>(__instance, "pawn") is Pawn noble) || !TryCost(original.Target, out int cost)) return;
  var inviter = __0;
  __result!.action = () => { if (Capturing) InviteNoble(inviter, noble, cost); else original(); };
 }

 static bool TryCost(object? holder, out int cost) {
  var field = holder == null ? null : AccessTools.Field(holder.GetType(), "honorCost");
  cost = field == null ? 0 : (int)field.GetValue(holder)!;
  return field != null;
 }

 static void InviteNoble(Pawn inviter, Pawn noble, int cost) {
  var script = DefDatabase<QuestScriptDef>.GetNamedSilentFail("VFEE_NobleVisit");
  // The other player may have invited the same noble first: then the noble is no longer away.
  if (script == null || inviter?.royalty == null || noble == null || !Find.WorldPawns.Contains(noble)) return;
  if (Find.QuestManager.QuestsListForReading.Any(q => q.root == script && !q.Historical && q.QuestLookTargets.Any(t => t.Thing == noble))) return;
  if (!inviter.royalty.TryRemoveFavor(Faction.OfEmpire, cost)) { Messages.Message("CommandCallRoyalAidNotEnoughFavor".Translate(), MessageTypeDefOf.RejectInput, false); return; }
  var slate = new Slate();
  slate.Set("noble", noble);
  slate.Set("honorCost", cost);
  QuestUtility.SendLetterQuestAvailable(QuestUtility.GenerateQuestAndMakeAvailable(script, slate));
 }

 // ---- Mods' additions to actions that RimCoop sends as commands ---------------------------

 static Type? gravData;

 // Gravtech is chosen into the mod's own field, by several research windows, before the game's choice is reached.
 static void Gravtech() {
  var utility = Named("VanillaGravshipExpanded.GravshipResearchUtility"); if (utility == null) return;
  gravData = Named("VanillaGravshipExpanded.World_ExposeData_Patch")!;
  Sync(nameof(ChooseGravtech)); Sync(nameof(StopGravtech));
  Prefix(utility, "SetGravshipResearch", nameof(GravtechPrefix));
  if (Named("VanillaGravshipExpanded.ResearchManager_StopProject_Patch") is Type stop) Prefix(stop, "Prefix", nameof(GravtechStopPrefix));
 }

 static bool GravtechPrefix(ResearchProjectDef __0, ref bool __result) {
  if (!Capturing || (Named("VanillaGravshipExpanded.GravshipResearchUtility") is Type utility
      && !(bool)Method(utility, "IsGravshipResearch").Invoke(null, new object[] { __0 })!)) return true;
  if (__0.PrerequisitesCompleted) ChooseGravtech(__0);
  __result = true;
  return false;
 }

 static void ChooseGravtech(ResearchProjectDef project) {
  if (project != null && !project.IsFinished && project.PrerequisitesCompleted) Field(gravData!, "currentGravtechProject").SetValue(null, project);
 }

 static bool GravtechStopPrefix(ResearchProjectDef __0) {
  if (!Capturing) return true;
  if (__0 != null && Equals(Field(gravData!, "currentGravtechProject").GetValue(null), __0)) StopGravtech(__0);
  return false;
 }

 static void StopGravtech(ResearchProjectDef project) {
  if (Equals(Field(gravData!, "currentGravtechProject").GetValue(null), project)) Field(gravData!, "currentGravtechProject").SetValue(null, null);
 }

 // A trade becomes a command, and the mods' postfixes ran at the click as well as in the command.
 static void TradeConsequences() {
  foreach (var name in new[] { "AlphaMemes.AlphaMemes_TradeDeal_TryExecute_Patch", "VanillaMemesExpanded.VanillaMemesExpanded_TradeDeal_TryExecute_Patch" })
   if (Named(name) is Type type) Prefix(type, "NotifySuccessfulTrade", nameof(OnlyShared));
 }

 static bool OnlyShared() => !Looking;

 static Type? troughPatches, trough;

 // What was copied from a trough is remembered by the mod on the computer that pressed Copy only.
 static void TroughClipboard() {
  troughPatches = Named("VanillaRanchingExpanded.VanillaRanchingExpanded_StorageSettingsClipboard_Patches"); if (troughPatches == null) return;
  trough = Named("VanillaRanchingExpanded.Building_AnimalTrough")!;
  Sync(nameof(SetTrough));
  Prefix(troughPatches, "Paste", nameof(TroughPaste));
 }

 static bool TroughPaste(StorageSettings __0) {
  if (!Session.LockstepActive) return true;
  if (!Looking || !(Field(troughPatches!, "copiedNutritionTarget").GetValue(null) is float value)) return false;
  if (Method(troughPatches!, "FindTrough").Invoke(null, new object[] { __0 }) is Thing found) SetTrough(found, value);
  return false;
 }

 static void SetTrough(Thing thing, float value) { if (thing != null && trough!.IsInstanceOfType(thing)) Method(trough, "SetNutritionTarget").Invoke(thing, new object[] { value }); }

 // At the click the bill does not exist yet (the command makes it), and the mod's postfix threw.
 static void AndroidBill() {
  if (Named("VREAndroids.HealthCardUtility_CreateSurgeryBill_Patch") is Type type) Prefix(type, "Postfix", nameof(BillMade));
 }

 static bool BillMade(Bill_Medical __0) => __0 != null;
}
}
