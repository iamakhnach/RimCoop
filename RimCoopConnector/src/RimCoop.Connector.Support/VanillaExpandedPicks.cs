using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.Serialization;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using RimWorld.QuestGen;
using UnityEngine;
using Verse;
using Verse.AI.Group;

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
///    pasting an animal trough's settings, a surgery bill for an android;
///  - Alpha Memes: changing the style of buildings; VEF: choosing a building's look; Drone Factory: a drone's name
///    and its standby checkbox.
/// </summary>
internal static partial class VanillaExpandedWindows {
 static void RegisterPicks() {
  Try("expertise", Expertise);
  Try("passion learning cache", PassionCache);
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
  Try("Gravship escape pods", EscapePods);
  Try("Gravship war pods", Warpods);
  Try("body size cache", BodySizes);
  Try("caches filled by the interface", InterfaceCaches);
  Try("pregnancy approaches", PregnancyApproaches);
  Try("noble invitation", Invitations);
  Try("gravtech research", Gravtech);
  Try("trade consequences", TradeConsequences);
  Try("trough clipboard", TroughClipboard);
  Try("android surgery bill", AndroidBill);
  Try("order consequences", OrderConsequences);
  Try("new faction window", NewFactions);
  Try("cleanup bin slider", BinSlider);
  Try("mercenary hiring", Hiring);
  Try("mood thoughts that act", ActingThoughts);
  Try("deserter plots", DeserterPlots);
  Try("imperial hierarchy tab", HierarchyTab);
  Try("ideology pages", IdeoPages);
  Try("vacuum roof colour", VacBarrierColor);
  Try("temperature steps", TemperatureSteps);
  Try("title bestowing", Bestowing);
  Try("court ceremonies", Ceremonies);
  Try("funeral material", FuneralMaterial);
  Try("abilities of worn apparel", ApparelAbilities);
  Try("insect horde waves", HordeWaves);
  Try("current process of a processor", CurrentProcess);
  Try("ending a map condition from the settings", MapConditionButton);
  Try("resetting trade prices from the settings", PriceResetButton);
  Try("Winston Waves stat bonus from the settings", StatBonusSetting);
  Try("drone self-repair column", DroneRepair);
  Try("asteroid name", AsteroidName);
  Try("tribal ethos text", Ethos);
  Try("research panel queue", PanelQueue);
  Try("hero gene resource packs", ResourcePacks);
  Try("tribal ethos lock", EthosLock);
  Try("pen animal checkboxes", PenAnimals);
  Try("PipeSystem process delete button", ProcessResetButton);
  Try("chunkskip chunks", Chunkskip);
  Try("gravship upkeep slider", UpkeepSlider);
  Try("genetron tuning sliders", TuningSliders);
  Try("genetron uranium level", UraniumLevel);
  Try("vehicle reload from fuel", VehicleReloads);
  Try("android self-repair checkbox", AndroidRepair);
  Try("trading news checkbox", FollowedNews);
  Try("Alpha Memes style windows", StyleWindows);
  Try("building graphic window", BuildingGraphics);
  Try("drone name", DroneName);
  Try("drone standby column", DroneStandby);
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

 // ---- VSE: how fast a skill is learnt -----------------------------------------------------

 // The mod remembers the rate the first time anyone asks, the skill tooltip included, and not every change of a passion
 // forgets it. A computer that had looked kept the old rate, so co-op counts it anew every time.
 static MethodInfo? passionRate;

 static void PassionCache() {
  if (!(Named("VSE.Passions.LearnRateFactorCache") is Type cache)) return;
  passionRate = Method(cache, "GetValueFor");
  Prefix(cache, "LearnRateFactorBase", nameof(PassionRatePrefix));
 }

 static bool PassionRatePrefix(SkillRecord __0, ref float __result) {
  if (!Session.LockstepActive) return true;
  __result = (float)passionRate!.Invoke(null, new object[] { __0 });
  return false;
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
  PsycastAreaCaches();
  GravEngineCache();
  TimedMemories();
  foreach (var (typeName, method, field) in new[] {
   ("VanillaSocialInteractionsExpanded.VSIE_Utils", "GetAverageOpinionOf", "averageOpinionOfCache"),
   ("VREAndroids.SocialInteractionUtility_CanInitiateRandomInteraction_Patch", "Postfix", "cachedResults"),
   ("VREAndroids.MentalBreaker_CanDoRandomMentalBreaks_Patch", "Postfix", "cachedResults"),
   ("VPEPuppeteer.MentalBreaker_CanDoRandomMentalBreaks_Patch", "Postfix", "cachedResults"),
   ("VanillaTraitsExpanded.ThoughtWorker_AnimalsInColony", "GetAllAnimals", "mapPawns"),
   ("VanillaPsycastsExpanded.NearbyFocusBoostCachingUtility", "GetOrCacheModifiedFociBoost", "cachedInfo"),
   ("VFEMech.MechanoidUplink", "GetAllPawns", "mapPawns") }) {
   var type = Named(typeName); if (type == null) continue;
   var target = Method(type, method);
   interfaceCaches[target] = Field(type, field);
   harmony.Patch(target, prefix: Own(nameof(CacheAside)), finalizer: Own(nameof(CacheBack)));
  }
  var hive = Named("VFEInsectoids.CompMaintenableHive");
  if (hive != null) harmony.Patch(AccessTools.PropertyGetter(hive, "MaintainedByHivenode"), prefix: Own(nameof(HiveCheckAside)), finalizer: Own(nameof(HiveCheckBack)));
 }

 static bool Looking => Session.LockstepActive && !Session.InSimulation;

 // Answers kept on an object for a number of ticks (a trait's look around the map, whether a ritual can start):
 // the interface asks too, and its answer was then the one the simulation of that computer used.
 static readonly Dictionary<MethodBase, FieldInfo[]> timedMemories = new Dictionary<MethodBase, FieldInfo[]>();

 static void TimedMemories() {
  foreach (var (typeName, method, fields) in new[] {
   ("VanillaTraitsExpanded.ThoughtWorker_ChildOfMountain", "HasEnoughMountainCheck", new[] { "mapChecks" }),
   ("VanillaTraitsExpanded.ThoughtWorker_ChildOfSea", "HasEnoughSeaCheck", new[] { "mapChecks" }),
   ("AlphaMemes.RitualObligationTarget_DreadnoughtCorpseStillValid", "CanUseTarget", new[] { "checkTick", "cachedObli" }),
   ("AlphaMemes.RitualObligationTargetWorker_FuneralThingExtended", "CanUseTargetInternal", new[] { "checkTick", "cacheTarget", "cacheObli" }),
   ("AlphaMemes.RitualObligationTargetWorker_HighTechThing", "CanUseTargetInternal", new[] { "checkTick", "cacheTarget" }),
   ("AlphaMemes.RitualBehaviorWorker_FuneralFramework", "CanStartRitualNow", new[] { "checkTick", "lastResult" }) }) {
   var type = Named(typeName); if (type == null) continue;
   var target = Method(type, method);
   timedMemories[target] = fields.Select(n => Field(type, n)).ToArray();
   harmony.Patch(target, prefix: Own(nameof(MemoryAside)), finalizer: Own(nameof(MemoryBack)));
  }
 }

 static void MemoryAside(object __instance, MethodBase __originalMethod, out object?[]? __state) {
  __state = null;
  if (!Looking) return;
  var fields = timedMemories[__originalMethod];
  __state = fields.Select(f => f.GetValue(__instance)).ToArray();
  // A table is filled in place: the look gets an empty one of its own.
  foreach (var field in fields)
   if (typeof(IDictionary).IsAssignableFrom(field.FieldType)) field.SetValue(__instance, Activator.CreateInstance(field.FieldType));
 }

 static void MemoryBack(object __instance, MethodBase __originalMethod, object?[]? __state) {
  if (__state == null) return;
  var fields = timedMemories[__originalMethod];
  for (int i = 0; i < fields.Length; i++) fields[i].SetValue(__instance, __state[i]);
 }

 // Psycasts keeps what lies around a cell (and its worth) until something appears or disappears there. A look at
 // a psyfocus number on one screen filled it, and meditation then used that older worth there.
 static FieldInfo[]? areaCaches;

 static void PsycastAreaCaches() {
  var cached = Named("VanillaPsycastsExpanded.GenRadialCached"); if (cached == null) return;
  areaCaches = new[] { "cache", "meditationFocusCache", "wealthCache" }.Select(n => Field(cached, n)).ToArray();
  var key = new[] { typeof(IntVec3), typeof(Map), typeof(float), typeof(bool) };
  foreach (var name in new[] { "RadialDistinctThingsAround", "WealthAround", "MeditationFociAround" })
   harmony.Patch(AccessTools.Method(cached, name, key) ?? throw new MissingMethodException(cached.FullName, name),
    prefix: Own(nameof(AreaAside)), finalizer: Own(nameof(AreaBack)));
 }

 static void AreaAside(out object?[]? __state) {
  __state = null;
  if (!Looking) return;
  __state = areaCaches!.Select(f => f.GetValue(null)).ToArray();
  foreach (var field in areaCaches!) field.SetValue(null, Activator.CreateInstance(field.FieldType));
 }

 static void AreaBack(object?[]? __state) {
  if (__state == null) return;
  for (int i = 0; i < areaCaches!.Length; i++) areaCaches[i].SetValue(null, __state[i]);
 }

 // Gravship remembers the player's grav engine, and for 250 ticks that there is none. A screen that asked while
 // there was none made the simulation of that computer miss an engine that appeared meanwhile. The interface
 // keeps a memory of its own, so it does not search every map on every frame.
 static FieldInfo? engineFound, engineMissedUntil;
 static object? interfaceEngine;
 static int interfaceMissedUntil;

 static void GravEngineCache() {
  var tracker = Named("VanillaGravshipExpanded.GravEngineTracker"); if (tracker == null) return;
  engineFound = Field(tracker, "Cached");
  engineMissedUntil = Field(tracker, "LastFailedRecacheTick");
  harmony.Patch(Method(tracker, "GetPlayerGravEngine"), prefix: Own(nameof(EngineAside)), finalizer: Own(nameof(EngineBack)));
 }

 static void EngineAside(out (object?, int)? __state) {
  __state = null;
  if (!Looking || Current.Game == null) return;
  __state = (engineFound!.GetValue(null), (int)engineMissedUntil!.GetValue(null));
  // A tick left over from another game would hide the engine from the interface for long.
  if (interfaceMissedUntil > Find.TickManager.TicksGame + 250) interfaceMissedUntil = 0;
  if (interfaceEngine is Thing gone && (!gone.Spawned || Find.Maps.IndexOf(gone.Map) < 0)) interfaceEngine = null;
  engineFound.SetValue(null, interfaceEngine);
  engineMissedUntil.SetValue(null, interfaceMissedUntil);
 }

 static void EngineBack((object?, int)? __state) {
  if (__state == null) return;
  interfaceEngine = engineFound!.GetValue(null);
  interfaceMissedUntil = (int)engineMissedUntil!.GetValue(null);
  engineFound.SetValue(null, __state.Value.Item1);
  engineMissedUntil.SetValue(null, __state.Value.Item2);
 }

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

 // ---- Vanilla Furniture Expanded: the slider of the cleanup bin ---------------------------
 // The slider sits in a button of the mod's own and wrote the bin's limit for the player who dragged it.

 static Type? binCommand, binComp;
 static float? binShown;
 static object? binShownFor;

 static void BinSlider() {
  binCommand = Named("VanillaFurnitureEC.Command_CleanupTarget");
  if (binCommand == null) return;
  binComp = Named("VanillaFurnitureEC.CompBinClean")!;
  Sync(nameof(SetCleanupTarget));
  harmony.Patch(Method(binCommand, "GizmoOnGUI"), prefix: Own(nameof(BinSliderEnter)), postfix: Own(nameof(BinSliderLeft)));
 }

 static void BinSliderEnter(object __instance, out float __state) {
  __state = 0f;
  if (!Capturing || !(Read(__instance, "comp") is ThingComp comp)) return;
  var field = Field(binComp!, "cleanupTarget");
  __state = (float)field.GetValue(comp)!;
  // While the button is held the slider shows what this player dragged it to, not yet the shared value.
  if (ReferenceEquals(binShownFor, comp) && binShown is float shown && Input.GetMouseButton(0)) field.SetValue(comp, shown);
  else { binShown = null; binShownFor = null; }
 }

 static void BinSliderLeft(object __instance, float __state) {
  if (!Capturing || !(Read(__instance, "comp") is ThingComp comp)) return;
  var field = Field(binComp!, "cleanupTarget");
  float now = (float)field.GetValue(comp)!;
  field.SetValue(comp, __state);
  if (now == (ReferenceEquals(binShownFor, comp) && binShown is float shown ? shown : __state)) return;
  binShown = now; binShownFor = comp;
  SetCleanupTarget(comp.parent, now);
 }

 static void SetCleanupTarget(Thing thing, float value) {
  if (thing is ThingWithComps owner && owner.AllComps.FirstOrDefault(binComp!.IsInstanceOfType) is ThingComp comp) Field(binComp!, "cleanupTarget").SetValue(comp, value);
 }

 // ---- controls that write a field by reference --------------------------------------------
 // A slider or checkbox handed the field itself changed it for the player who touched it. The value is noted before
 // the window draws; a change is taken back and sent as a command.

 readonly struct Shared {
  public readonly object? Owner; public readonly FieldInfo Field; public readonly object? Before; public readonly Action<object> Send;
  public Shared(object? owner, FieldInfo field, Action<object> send) { Owner = owner; Field = field; Before = field.GetValue(owner); Send = send; }
 }

 // What this player is dragging a control to, until the shared value catches up.
 static readonly Dictionary<(object?, FieldInfo), object> dragged = new Dictionary<(object?, FieldInfo), object>();

 static List<Shared>? SharedEnter(Func<IEnumerable<(object? owner, FieldInfo field, Action<object> send)>> targets) {
  if (!Capturing) return null;
  if (!Input.GetMouseButton(0)) dragged.Clear();
  var watched = targets().Select(t => new Shared(t.owner, t.field, t.send)).ToList();
  foreach (var w in watched) if (dragged.TryGetValue((w.Owner, w.Field), out var shown)) w.Field.SetValue(w.Owner, shown);
  return watched;
 }

 static void SharedLeft(List<Shared>? __state) {
  if (__state == null) return;
  foreach (var w in __state) {
   var now = w.Field.GetValue(w.Owner)!;
   w.Field.SetValue(w.Owner, w.Before);
   if (Equals(now, dragged.TryGetValue((w.Owner, w.Field), out var shown) ? shown : w.Before)) continue;
   dragged[(w.Owner, w.Field)] = now;
   w.Send(now);
  }
 }

 static void Controls(MethodInfo draw, string enter) => harmony.Patch(draw, prefix: Own(enter), finalizer: Own(nameof(SharedLeft)));

 static Type? upkeepPatch, genetronUpkeep, genetronFuel, syntheticBody, tradingManager;

 static void UpkeepSlider() {
  var window = Named("VanillaGravshipExpanded.Window_SetDesiredMaintenance"); if (window == null) return;
  upkeepPatch = Named("VanillaGravshipExpanded.World_ExposeData_Patch")!;
  Sync(nameof(SetUpkeep));
  Controls(Method(window, "DoWindowContents"), nameof(UpkeepEnter));
 }

 static void UpkeepEnter(out List<Shared>? __state) => __state = SharedEnter(() => new (object?, FieldInfo, Action<object>)[] { (null, Field(upkeepPatch!, "maintenanceThreshold"), v => SetUpkeep((float)v)) });
 static void SetUpkeep(float value) => Field(upkeepPatch!, "maintenanceThreshold").SetValue(null, value);

 static void TuningSliders() {
  if (Named("VanillaQuestsExpandedTheGenerator.Window_Tuning") == null) return;
  genetronUpkeep = Named("VanillaQuestsExpandedTheGenerator.Building_GenetronWithMaintenance")!;
  genetronFuel = Named("VanillaQuestsExpandedTheGenerator.CompRefuelableWithOverdrive")!;
  Sync(nameof(SetTuning));
  foreach (var name in new[] { "Window_Tuning", "Window_FineTuning", "Window_SteamTuning" })
   Controls(Method(Named("VanillaQuestsExpandedTheGenerator." + name)!, "DoWindowContents"), nameof(TuningEnter));
 }

 static void TuningEnter(object __instance, out List<Shared>? __state) => __state = SharedEnter(() => {
  var targets = new List<(object?, FieldInfo, Action<object>)>();
  if (!(Read(__instance, "building") is ThingWithComps building)) return targets;
  if (genetronUpkeep!.IsInstanceOfType(building)) targets.Add((building, Field(genetronUpkeep, "maintenanceMultiplier"), v => SetTuning(building, true, (float)v)));
  if (building.AllComps.FirstOrDefault(genetronFuel!.IsInstanceOfType) is ThingComp fuel) targets.Add((fuel, Field(genetronFuel, "tuningMultiplier"), v => SetTuning(building, false, (float)v)));
  return targets;
 });

 static void SetTuning(Thing building, bool upkeep, float value) {
  if (!(building is ThingWithComps owner)) return;
  if (upkeep) { if (genetronUpkeep!.IsInstanceOfType(owner)) Field(genetronUpkeep, "maintenanceMultiplier").SetValue(owner, value); }
  else if (owner.AllComps.FirstOrDefault(genetronFuel!.IsInstanceOfType) is ThingComp fuel) Field(genetronFuel!, "tuningMultiplier").SetValue(fuel, value);
 }

 // The level window of the nuclear generators is opened for the player who pressed the button, with every selected
 // generator in it (a replayed press would know only the first one); what it confirms is the command.
 static Type? uraniumCommand;

 static void UraniumLevel() {
  uraniumCommand = Named("VanillaQuestsExpandedTheGenerator.Command_SetTargetUraniumLevel"); if (uraniumCommand == null) return;
  Sync(nameof(SetUraniumLevel));
  GizmoInput.LocalOnly.Add(uraniumCommand);
  harmony.Patch(Method(uraniumCommand, "ProcessInput"), postfix: Own(nameof(UraniumWindowOpened)));
 }

 static void UraniumWindowOpened(object __instance) {
  if (!Capturing || !(Find.WindowStack.Windows.OfType<Dialog_Slider>().LastOrDefault() is Dialog_Slider window)) return;
  var buildings = ((IEnumerable)Get(__instance, "refuelables")!).Cast<ThingComp>().Select(c => c.parent).ToList();
  AccessTools.Field(typeof(Dialog_Slider), "confirmAction").SetValue(window, (Action<int>)(value => { foreach (var building in buildings) SetUraniumLevel(building, value); }));
 }

 static void SetUraniumLevel(Thing building, int value) {
  if ((building as ThingWithComps)?.AllComps.FirstOrDefault(genetronFuel!.IsInstanceOfType) is CompRefuelable fuel) fuel.TargetFuelLevel = value;
 }

 // ---- Vanilla Vehicles Expanded: reloading from the vehicle's fuel ---------------------------

 static Type? reloadableVerbs;
 /// <summary>The right-click "reload" of a vehicle's charged verb, and the two buttons of its fuel turret: the turret
 /// overrides the methods of Vehicle Framework that are otherwise captured.</summary>
 static void VehicleReloads() {
  reloadableVerbs = Named("VanillaVehiclesExpanded.CompReloadableWithVerbs"); if (reloadableVerbs == null) return;
  Sync(nameof(ReloadVehicleVerb));
  harmony.Patch(Method(reloadableVerbs, "TryReload"), prefix: Own(nameof(VehicleReloadPrefix)));
  if (Named("VanillaVehiclesExpanded.FueledVehicleTurret") is not Type turret) return;
  harmony.Patch(AccessTools.DeclaredMethod(turret, "TryClearChamber"), prefix: Own(nameof(FuelTurretClearPrefix)));
  harmony.Patch(AccessTools.DeclaredMethod(turret, "Reload", new[] { typeof(ThingDef), typeof(bool) }), prefix: Own(nameof(FuelTurretReloadPrefix)));
 }
 static List<Verb> VehicleVerbs(ThingComp comp) => (List<Verb>)AccessTools.Property(reloadableVerbs, "AllVerbs")!.GetValue(comp)!;
 static bool VehicleReloadPrefix(ThingComp __instance, Verb __0) {
  if (!Capturing) return true;
  int index = VehicleVerbs(__instance).IndexOf(__0);
  if (index < 0) return true;
  // The comp's place among the vehicle's comps of this kind: a vehicle may carry several.
  ReloadVehicleVerb(__instance.parent, __instance.parent.AllComps.Where(reloadableVerbs!.IsInstanceOfType).ToList().IndexOf(__instance), index);
  return false;
 }
 static void ReloadVehicleVerb(Thing vehicle, int comp, int verb) {
  var found = (vehicle as ThingWithComps)?.AllComps.Where(reloadableVerbs!.IsInstanceOfType).ElementAtOrDefault(comp);
  if (found == null || VehicleVerbs(found).ElementAtOrDefault(verb) is not Verb chosen) return;
  Method(reloadableVerbs!, "TryReload").Invoke(found, new object[] { chosen });
 }
 static bool FuelTurretClearPrefix(object __instance) => VehicleControls.CaptureTurret(__instance, "TryClearChamber", null);
 static bool FuelTurretReloadPrefix(object __instance) => VehicleControls.CaptureTurret(__instance, "ReloadNow", null);

 static void AndroidRepair() {
  var card = Named("VREAndroids.HealthCardUtility_DrawOverviewTab_Patch"); if (card == null) return;
  syntheticBody = Named("VREAndroids.Gene_SyntheticBody")!;
  Sync(nameof(SetAndroidRepair));
  Controls(Method(card, "DrawOverviewTabAndroid"), nameof(RepairEnter));
 }

 static void RepairEnter(object[] __args, out List<Shared>? __state) => __state = SharedEnter(() => {
  var targets = new List<(object?, FieldInfo, Action<object>)>();
  if (__args.OfType<Pawn>().FirstOrDefault() is Pawn pawn && __args.FirstOrDefault(a => syntheticBody!.IsInstanceOfType(a)) is Gene gene)
   targets.Add((gene, Field(syntheticBody!, "autoRepair"), v => SetAndroidRepair(pawn, (bool)v)));
  return targets;
 });

 static void SetAndroidRepair(Pawn pawn, bool value) {
  if (pawn?.genes?.GenesListForReading.FirstOrDefault(syntheticBody!.IsInstanceOfType) is Gene gene) Field(syntheticBody!, "autoRepair").SetValue(gene, value);
 }

 static void FollowedNews() {
  var market = Named("VanillaTradingExpanded.Window_StockMarket"); if (market == null) return;
  tradingManager = Named("VanillaTradingExpanded.TradingManager")!;
  Sync(nameof(FollowNews));
  Controls(Method(market, "DoWindowContents"), nameof(NewsEnter));
 }

 static IList? Companies() => Component(tradingManager!) is object manager ? (IList?)Read(manager, "companies") : null;

 static void NewsEnter(out List<Shared>? __state) => __state = SharedEnter(() => {
  var targets = new List<(object?, FieldInfo, Action<object>)>();
  if (Companies() is IList companies)
   for (int i = 0; i < companies.Count; i++) {
    int index = i;
    targets.Add((companies[i], Field(companies[i]!.GetType(), "playerFollowsNews"), v => FollowNews(index, (bool)v)));
   }
  return targets;
 });

 static void FollowNews(int index, bool value) {
  if (Companies() is IList companies && index >= 0 && index < companies.Count) Field(companies[index]!.GetType(), "playerFollowsNews").SetValue(companies[index], value);
 }

 // ---- Vanilla Psycasts Expanded: Chunkskip ------------------------------------------------
 // The ability kept the chunks it found for a target for good, also those found while a player was only aiming, and
 // did not save them: the cast then moved different chunks on different computers. In a shared game it looks anew.

 static void Chunkskip() {
  var ability = Named("VanillaPsycastsExpanded.Skipmaster.Ability_Chunkskip");
  if (ability != null) Prefix(ability, "FindClosestChunks", nameof(ForgetChunks));
 }

 static void ForgetChunks(object __instance) { if (Session.LockstepActive && Read(__instance, "foundChunksCache") is IDictionary found) found.Clear(); }

 // ---- thoughts whose mood value also does something ---------------------------------------
 // The first time the game asks these memories for their mood, they add a condition or drop other memories. The
 // needs tab asks too, so it happened earlier on the computer of the player who looked.

 static void ActingThoughts() {
  foreach (var (type, done) in new[] { ("VEF.Cooking.Thought_Hediff", "added"), ("AlphaMemes.Thought_Catharsis", "appliedOnce"), ("VanillaMemesExpanded.Thought_DisableFirstDefeatThought", "removedOnce") }) {
   if (!(Named(type) is Type thought)) continue;
   thoughtDone[thought] = Field(thought, done);
   harmony.Patch(Method(thought, "MoodOffset"), prefix: Own(nameof(ThoughtLooked)), finalizer: Own(nameof(ThoughtLookedAfter)));
  }
 }

 static readonly Dictionary<Type, FieldInfo> thoughtDone = new Dictionary<Type, FieldInfo>();

 static void ThoughtLooked(object __instance, out FieldInfo? __state) {
  __state = null;
  if (!Looking || !thoughtDone.TryGetValue(__instance.GetType(), out var done) || (bool)done.GetValue(__instance)!) return;
  done.SetValue(__instance, true);
  __state = done;
 }

 static void ThoughtLookedAfter(object __instance, FieldInfo? __state) => __state?.SetValue(__instance, false);

 // ---- Vanilla Factions Expanded, Deserters: the plot missions -----------------------------
 // The list was made when a player first opened the deserter window, with that player's own names and order.
 // It is made when the world is ready instead, the same everywhere.

 static Type? deserters;

 static void DeserterPlots() {
  deserters = Named("VFED.WorldComponent_Deserters");
  if (deserters == null) return;
  harmony.Patch(Method(typeof(World), nameof(World.FinalizeInit)), postfix: Own(nameof(MakePlots)));
 }

 static void MakePlots(World __instance) {
  var component = __instance.components.FirstOrDefault(deserters!.IsInstanceOfType);
  if (component == null || !(Read(component, "PlotMissions") is IList plots) || plots.Count > 0) return;
  Rand.PushState(__instance.info.Seed ^ 0x564644);
  try { Method(deserters, "InitializePlots").Invoke(component, null); }
  catch (Exception e) { Log.Warning("[RimCoop Connector] Deserter plots: " + (e.InnerException ?? e).Message); }
  finally { Rand.PopState(); }
 }

 // ---- Vanilla Factions Expanded, Empire: the hierarchy tab --------------------------------
 // Opening the tab refreshed the list of title holders, creating new nobles for that player alone.

 static Type? hierarchy;
 static bool openingHierarchy;

 static void HierarchyTab() {
  var tab = Named("VFEEmpire.RoyaltyTabWorker_Hierarchy");
  if (tab == null) return;
  hierarchy = Named("VFEEmpire.WorldComponent_Hierarchy")!;
  Sync(nameof(RefreshHierarchy));
  harmony.Patch(Method(tab, "Notify_Open"), prefix: Own(nameof(HierarchyOpens)), finalizer: Own(nameof(HierarchyOpened)));
  Prefix(hierarchy, "RefreshPawns", nameof(HierarchyRefresh));
  Prefix(Named("VFEEmpire.EmpireUtility")!, "Notify_ColonistsChanged", nameof(HierarchyColonists));
 }

 static void HierarchyOpens() => openingHierarchy = true;
 static void HierarchyOpened() => openingHierarchy = false;
 static bool HierarchyColonists() => !(openingHierarchy && Looking);

 static bool HierarchyRefresh() {
  if (!openingHierarchy || !Looking) return true;
  RefreshHierarchy();
  return false;
 }

 static void RefreshHierarchy() {
  if (Component(hierarchy!) is not object all) return;
  Method(Named("VFEEmpire.EmpireUtility")!, "Notify_ColonistsChanged").Invoke(null, null);
  Method(hierarchy!, "RefreshPawns").Invoke(all, new object[] { false });
 }

 // ---- Vanilla Ideology Expanded and Tribals: the pages that set up an ideoligion ---------
 // These windows are opened by the shared simulation and change the ideoligions click by click as their player
 // goes on: no command covers them. They are the host's alone, everyone continues from the host's result.
 static void IdeoPages() {
  foreach (var name in new[] { "VIESAS.Window_ConfigureIdeo", "VIESAS.Page_ConfigureIdeo_Colonists", "VIESAS.Page_ConfigureFluidIdeo_Colonists",
     "VFETribals.Page_ConfigureIdeo_Colonists", "VFETribals.Page_ConfigureFluidIdeo_Colonists" })
   if (Named(name) is Type page) HostOnlyWindows.AddSolo(page.FullName);
 }

 // ---- Vanilla Gravship Expanded: the colour of built vacuum roofs ------------------------

 static Type? vacBarrier;

 static void VacBarrierColor() {
  var picker = Named("VanillaGravshipExpanded.Dialog_VacBarrierColorPicker"); if (picker == null) return;
  vacBarrier = Named("VanillaGravshipExpanded.Building_VacBarrier_Recolorable")!;
  Sync(nameof(PaintBarriers));
  Prefix(picker, "SaveColor", nameof(BarrierColor));
  barrierFrame = Field(vacBarrier, "LastBarrierGizmoUpdateFrameCount");
  Prefix(vacBarrier, "GetGizmos", nameof(BarrierGizmos));
 }

 static FieldInfo? barrierFrame;

 // The colour buttons are built by the first selected barrier of a frame only. A replayed press rebuilds them in the same
 // frame on one computer and not on another, and the button would be missing there.
 static void BarrierGizmos() { if (Session.InSimulation) barrierFrame!.SetValue(null, -1); }

 // ---- Temperature Expanded: the network thermostat's steps ----

 static void TemperatureSteps() {
  if (Named("VanillaTemperatureExpanded.Buildings.Building_AcControlUnit") is Type unit) Prefix(unit, "RoundedToCurrentTempModeOffset", nameof(TemperatureStep));
 }

 // The step was rounded in the units of the player's own settings (1 degree Fahrenheit is 0.55 Celsius), and every computer
 // applied its own.
 static bool TemperatureStep(float __0, ref float __result) {
  if (!Session.LockstepControllingClock) return true;
  __result = __0;
  return false;
 }

 // ---- Vanilla Expanded Framework: abilities given by a piece of apparel ---------------------

 // They were tied to their wearer when the wearer's buttons were first drawn, which also put autocast back to its default:
 // on the computer of the player who selected the pawn, and nowhere else. They are now tied when the apparel is put on and
 // when the game is loaded, the same for everyone.
 static void ApparelAbilities() {
  var comp = Named("VEF.Abilities.CompAbilitiesApparel"); if (comp == null) return;
  harmony.Patch(Method(comp, "PostExposeData"), postfix: Own(nameof(ApparelLoaded)));
  harmony.Patch(Method(typeof(ThingComp), nameof(ThingComp.Notify_Equipped)), postfix: Own(nameof(ApparelPutOn)));
  apparelAbilities = comp;
 }

 static Type? apparelAbilities;

 static void ApparelLoaded(ThingComp __instance) { if (Scribe.mode == LoadSaveMode.PostLoadInit) TieToWearer(__instance); }
 static void ApparelPutOn(ThingComp __instance) { if (apparelAbilities!.IsInstanceOfType(__instance)) TieToWearer(__instance); }

 static void TieToWearer(ThingComp comp) {
  var wearer = (comp.parent as Apparel)?.Wearer;
  if (wearer == null || Get(comp, "pawn") == wearer) return;
  Field(comp.GetType(), "pawn").SetValue(comp, wearer);
  foreach (var ability in (IEnumerable)Get(comp, "givenAbilities")!) {
   // A loaded ability already knows this wearer: setting it up again would forget its autocast choice.
   if (Get(ability, "pawn") == wearer) continue;
   Field(ability.GetType(), "pawn").SetValue(ability, wearer);
   Method(ability.GetType(), "Init", Type.EmptyTypes).Invoke(ability, null);
  }
 }

 // ---- Vanilla Factions Expanded - Insectoids 2: horde mode ----------------------------------

 // Who comes with the next wave was decided by the wave panel the first time it was drawn, so every player got their own
 // answer, and the raid was built from it. The shared game now decides it on its tick; the panel waits for that.
 static void HordeWaves() {
  var manager = Named("VFEInsectoids.HordeModeManager"); if (manager == null) return;
  harmony.Patch(Method(manager, "Tick"), prefix: Own(nameof(DecideWave)));
  harmony.Patch(Method(manager, "DrawWaveOverlay"), prefix: Own(nameof(WaveDecided)));
  // The raid seeded its lord with the address of a list in memory, different on every computer.
  harmony.Patch(Method(Named("VFEInsectoids.IncidentWorker_HordeWaveRaid")!, "TryExecuteWorker"), transpiler: Own(nameof(SharedRaidSeed)));
 }

 static object? CurrentWave(object manager) => Get(manager, "waveActivities") is IList { Count: > 0 } waves ? waves[0] : null;

 static void DecideWave(object __instance) {
  if (Find.AnyPlayerHomeMap != null && CurrentWave(__instance) is { } wave && Get(wave, "insects") == null) Call(wave, "FormRaidComposition");
 }

 static bool WaveDecided(object __instance) => CurrentWave(__instance) is { } wave && Get(wave, "insects") != null;

 static int RaidSeed(object _) => Rand.Int;

 static IEnumerable<CodeInstruction> SharedRaidSeed(IEnumerable<CodeInstruction> instructions) {
  var found = false;
  foreach (var instruction in instructions) {
   if (instruction.operand is MethodInfo { Name: nameof(GetHashCode), DeclaringType: var type } && type == typeof(object)) {
    found = true;
    instruction.opcode = OpCodes.Call;
    instruction.operand = AccessTools.Method(typeof(VanillaExpandedWindows), nameof(RaidSeed));
   }
   yield return instruction;
  }
  if (!found) throw new InvalidOperationException("the raid seed was not found");
 }

 // ---- Pipe System: the process a processor is working on -------------------------------------

 // Drawing the processor's tab picked that process and saved the choice in the building, on one computer only. The tab
 // still shows what would be picked; only the shared game keeps it.
 static void CurrentProcess() {
  var stack = Named("PipeSystem.ProcessStack"); if (stack == null) return;
  harmony.Patch(AccessTools.PropertyGetter(stack, "FirstCanDo"), prefix: Own(nameof(KeepProcess)), postfix: Own(nameof(RestoreProcess)));
 }

 static void KeepProcess(object __instance, out object? __state) => __state = Get(__instance, "currentProcess");

 static void RestoreProcess(object __instance, object? __state) {
  if (Capturing && __state == null) Field(__instance.GetType(), "currentProcess").SetValue(__instance, null);
 }

 // ---- Vanilla Events Expanded: "stop a map condition" in the mod settings ----

 // The button ended the condition straight from the settings window, for the player who pressed it only.
 static void MapConditionButton() {
  var settings = Named("VEE.Settings.VEESettings"); if (settings == null) return;
  Sync(nameof(EndMapCondition)); Sync(nameof(EndWorldCondition));
  Prefix(settings, "ResetMapCondButton", nameof(MapConditionMenu));
  Prefix(settings, "ResetWorldCondButton", nameof(WorldConditionMenu));
 }

 static bool WorldConditionMenu(Rect __0) {
  if (!Session.LockstepControllingClock) return true;
  if (!Widgets.ButtonText(__0, "VEE_StopWorldCondition".Translate()) || Find.World == null) return false;
  var options = Find.World.gameConditionManager.ActiveConditions.Where(c => !c.Permanent)
   .Select(c => { int id = c.uniqueID; return new FloatMenuOption(c.Label, () => EndWorldCondition(id)); }).ToList();
  if (options.Count == 0) options.Add(new FloatMenuOption("None".Translate(), null));
  Find.WindowStack.Add(new FloatMenu(options));
  return false;
 }

 static void EndWorldCondition(int conditionId) => Find.World.gameConditionManager.ActiveConditions.FirstOrDefault(c => c.uniqueID == conditionId)?.End();

 static bool MapConditionMenu(Rect __0) {
  if (!Session.LockstepControllingClock) return true;
  if (!Widgets.ButtonText(__0, "VEE_StopMapCondition".Translate()) || Find.CurrentMap == null) return false;
  var map = Find.CurrentMap;
  var options = map.gameConditionManager.ActiveConditions.Where(c => !c.Permanent)
   .Select(c => { int id = c.uniqueID; return new FloatMenuOption(c.Label, () => EndMapCondition(map.uniqueID, id)); }).ToList();
  if (options.Count == 0) options.Add(new FloatMenuOption("None".Translate(), null));
  Find.WindowStack.Add(new FloatMenu(options));
  return false;
 }

 static void EndMapCondition(int mapId, int conditionId) =>
  Find.Maps.FirstOrDefault(m => m.uniqueID == mapId)?.gameConditionManager.ActiveConditions.FirstOrDefault(c => c.uniqueID == conditionId)?.End();

 // ---- Trading Expanded: "reset price changes" in the mod settings --------------------------

 static void PriceResetButton() {
  var mod = Named("VanillaTradingExpanded.VanillaTradingExpandedMod"); if (mod == null) return;
  Sync(nameof(ResetTradePrices));
  harmony.Patch(Method(mod, "DoSettingsWindowContents"), transpiler: Own(nameof(PriceResetClick)));
 }

 static IEnumerable<CodeInstruction> PriceResetClick(IEnumerable<CodeInstruction> instructions) {
  bool label = false, done = false;
  foreach (var i in instructions) {
   yield return i;
   if (i.opcode == OpCodes.Ldstr && (string)i.operand == "VTE.ResetPriceChanges") label = true;
   else if (label && !done && i.operand is MethodInfo m && m.Name == "ButtonText") {
    done = true;
    yield return new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(VanillaExpandedWindows), nameof(PriceReset)));
   }
  }
  if (!done) throw new InvalidOperationException("the reset button was not found");
 }

 static bool PriceReset(bool clicked) {
  if (!Session.LockstepControllingClock) return clicked;
  if (clicked) ResetTradePrices();
  return false;
 }

 static void ResetTradePrices() {
  var manager = Component(Named("VanillaTradingExpanded.TradingManager")!); if (manager == null) return;
  foreach (var name in new[] { "priceModifiers", "thingsAffectedBySoldPurchasedMarketValue", "priceHistoryRecorders" }) Call(Read(manager, name)!, "Clear");
  Call(manager, "GenerateAllPriceRecorders");
 }

 // ---- Winston Waves: closing the mod settings gave or took the raid stat bonus --------------

 static Type? winston;

 static void StatBonusSetting() {
  winston = Named("VSEWW.MapComponent_Winston"); if (winston == null) return;
  Sync(nameof(SetStatBonus));
  Prefix(winston, "AddStatHediff", nameof(StatBonusOn));
  Prefix(winston, "RemoveStatHediff", nameof(StatBonusOff));
 }

 static bool StatBonusOn(MapComponent __instance) { if (!Capturing) return true; SetStatBonus(__instance.map.uniqueID, true); return false; }
 static bool StatBonusOff(MapComponent __instance) { if (!Capturing) return true; SetStatBonus(__instance.map.uniqueID, false); return false; }

 static void SetStatBonus(int mapId, bool on) {
  var component = Find.Maps.FirstOrDefault(m => m.uniqueID == mapId)?.components.FirstOrDefault(c => winston!.IsInstanceOfType(c));
  if (component != null) Call(component, on ? "AddStatHediff" : "RemoveStatHediff");
 }

 // ---- Alpha Memes: what a funeral's offering is made of ----

 // The ritual window of one player picked a material (at random from the stock of the map in view) and left it on the mod's
 // shared description; the funeral used it. At the funeral it is now the material the players chose for it, the same for all.
 static void FuneralMaterial() {
  var spawner = Named("AlphaMemes.FuneralFramework_ThingToSpawn"); if (spawner != null) Prefix(spawner, "DestroyThingsUsed", nameof(FuneralMaterialShared));
 }

 static void FuneralMaterialShared(object __instance, LordJob_Ritual __0) {
  var behavior = __0.Ritual?.behavior;
  if (Session.LockstepControllingClock && behavior != null) Write(__instance, "stuffDefToSpawn", Read(behavior, "stuffToUse"));
 }

 // ---- Empire: the title chosen for a bestowing ceremony ----

 static Type? bestow;

 // The confirmation of the ceremony's window wrote the title and the ability on the computer of the player who pressed it
 // only. The use of the ability follows the ceremony to everyone, so they are written there.
 static void Bestowing() {
  bestow = Named("VFEEmpire.CompAbilityEffect_StartBestowing"); if (bestow == null) return;
  harmony.Patch(AccessTools.Method(typeof(Ability), nameof(Ability.QueueCastingJob), new[] { typeof(LocalTargetInfo), typeof(LocalTargetInfo) }), prefix: Own(nameof(BestowCast)));
 }

 static void BestowCast(Ability __instance, LocalTargetInfo __0) {
  if (Capturing || __0.Pawn == null) return;
  var comp = __instance.comps?.FirstOrDefault(c => bestow!.IsInstanceOfType(c));
  if (comp == null) return;
  var behavior = (Method(bestow!, "RitualForTarget").Invoke(comp, new object[] { __0.Pawn }) as Precept_Ritual)?.behavior;
  if (behavior == null || behavior.GetType().Name != "RitualBehaviorWorker_BestowTitle") return;
  Field(behavior.GetType(), "defToBestow").SetValue(behavior, Read(comp.props, "titleDef"));
  Field(behavior.GetType(), "startAbility").SetValue(behavior, __instance);
 }

 static bool BarrierColor(object __instance, Color __0) {
  if (!Capturing) return true;
  PaintBarriers(((IEnumerable)Read(__instance, "extraVacBarriers")!).Cast<Thing>().ToList(), __0);
  return false;
 }

 static void PaintBarriers(List<Thing> barriers, Color color) {
  foreach (var barrier in barriers)
   if (barrier != null && vacBarrier!.IsInstanceOfType(barrier)) { Field(vacBarrier, "barrierColor").SetValue(barrier, color); barrier.Notify_ColorChanged(); }
 }

 // ---- names and texts typed into a mod's window -------------------------------------------

 static void AsteroidName() {
  if (Named("VanillaGravshipExpanded.Window_RenameAsteroid") == null) return;
  Sync(nameof(RenameSpace));
  harmony.Patch(AccessTools.PropertySetter(typeof(SpaceMapParent), nameof(SpaceMapParent.Name)), prefix: Own(nameof(SpaceName)));
 }

 static bool SpaceName(SpaceMapParent __instance, string __0) {
  if (!Capturing) return true;
  RenameSpace(__instance, __0);
  return false;
 }

 static void RenameSpace(WorldObject place, string name) { if (place is SpaceMapParent space) space.Name = name; }

 static Type? tribals;

 static void Ethos() {
  var dialog = Named("VFETribals.Dialog_EditEthos"); if (dialog == null) return;
  tribals = Named("VFETribals.GameComponent_Tribals")!;
  Sync(nameof(SetEthos));
  Prefix(dialog, "ApplyChanges", nameof(EthosPrefix));
 }

 static bool EthosPrefix(Window __instance) {
  if (!Capturing) return true;
  SetEthos((string)Read(__instance, "newDescription")!);
  __instance.Close();
  return false;
 }

 static void SetEthos(string text) {
  if (!(Component(tribals!) is object component)) return;
  Write(component, "ethos", text);
  Write(component, "ethosLocked", true);
 }

 // ---- Vanilla Factions Tribals: the lock of the ethos text --------------------------------

 static void EthosLock() {
  var window = Named("VFETribals.Window_CustomizeCornerstones"); if (window == null) return;
  tribals = Named("VFETribals.GameComponent_Tribals")!;
  Sync(nameof(SetEthosLock));
  harmony.Patch(Method(window, "DoEthos"), prefix: Own(nameof(LockEnter)), finalizer: Own(nameof(LockLeft)));
 }

 static void LockEnter(out (string?, bool)? __state) => __state = Capturing && Component(tribals!) is object all ? ((string?)Read(all, "ethos"), (bool)Read(all, "ethosLocked")!) : null;

 static void LockLeft((string? text, bool locked)? __state) {
  if (__state == null || !(Component(tribals!) is object all)) return;
  var (text, locked) = __state.Value;
  var now = ((string?)Read(all, "ethos"), (bool)Read(all, "ethosLocked")!);
  if (now.Item1 == text && now.Item2 == locked) return;
  Write(all, "ethos", text); Write(all, "ethosLocked", locked);
  SetEthosLock(now.Item1, now.Item2);
 }

 static void SetEthosLock(string? text, bool locked) {
  if (!(Component(tribals!) is object all)) return;
  Write(all, "ethos", text); Write(all, "ethosLocked", locked);
 }

 // ---- Vanilla Ranching Expanded: which animals a pen marker takes -------------------------

 static Type? penPatch, penAssignments;

 static void PenAnimals() {
  var patch = Named("VanillaRanchingExpanded.Listing_TreeThingFilter_DoThingDef_Patch"); if (patch == null) return;
  penPatch = Named("VanillaRanchingExpanded.ITab_PenAnimals_FillTab_Patch")!;
  penAssignments = Named("VanillaRanchingExpanded.CompAnimalAssignments")!;
  Sync(nameof(SetPenAnimal));
  harmony.Patch(Method(patch, "Postfix"), prefix: Own(nameof(PenEnter)), finalizer: Own(nameof(PenLeft)));
 }

 static HashSet<Pawn> PenSet(ThingComp comp, string name) => (HashSet<Pawn>)Read(comp, name)!;

 static void PenEnter(out (ThingComp comp, List<Pawn> included, List<Pawn> excluded)? __state) {
  __state = null;
  if (Capturing && Field(penPatch!, "currentPenMarker").GetValue(null) is ThingComp marker && marker.parent.AllComps.FirstOrDefault(penAssignments!.IsInstanceOfType) is ThingComp comp)
   __state = (comp, PenSet(comp, "forceIncluded").ToList(), PenSet(comp, "forceExcluded").ToList());
 }

 static void PenLeft((ThingComp comp, List<Pawn> included, List<Pawn> excluded)? __state) {
  if (!(__state is (ThingComp comp, List<Pawn> included, List<Pawn> excluded))) return;
  var wantedIn = PenSet(comp, "forceIncluded"); var wantedOut = PenSet(comp, "forceExcluded");
  var changed = wantedIn.Except(included).Concat(included.Except(wantedIn)).Concat(wantedOut.Except(excluded)).Concat(excluded.Except(wantedOut)).Distinct()
   .Select(p => (pawn: p, taken: wantedIn.Contains(p), refused: wantedOut.Contains(p))).ToList();
  if (changed.Count == 0) return;
  wantedIn.Clear(); wantedIn.UnionWith(included); wantedOut.Clear(); wantedOut.UnionWith(excluded);
  foreach (var c in changed) SetPenAnimal(comp.parent, c.pawn, c.taken, c.refused);
 }

 static void SetPenAnimal(Thing marker, Pawn animal, bool taken, bool refused) {
  if (animal == null || !(marker is ThingWithComps owner) || !(owner.AllComps.FirstOrDefault(penAssignments!.IsInstanceOfType) is ThingComp comp)) return;
  if (taken) PenSet(comp, "forceIncluded").Add(animal); else PenSet(comp, "forceIncluded").Remove(animal);
  if (refused) PenSet(comp, "forceExcluded").Add(animal); else PenSet(comp, "forceExcluded").Remove(animal);
 }

 // ---- PipeSystem: the delete button of a process without settings -------------------------
 // It reset the process for the clicking player before the deletion was sent; the command resets it itself.

 static void ProcessResetButton() {
  var type = Named("PipeSystem.Process"); if (type == null) return;
  Prefix(type, "ResetProcess", nameof(NotFromClick));
 }

 static bool NotFromClick() => !Capturing;

 // ---- Vanilla Research Panel: the research queue -----------------------------------------
 // The queue is saved with the world and picks the next project in ticks; clicks changed it for one player.

 static Type? researchQueue;

 static void PanelQueue() {
  var window = Named("Vanilla_Research_Panel__Queue.MainTabWindow_Research_New") ?? Named("ResearchExpanded.MainTabWindow_Research_New") ?? Named("MainTabWindow_Research_New");
  if (window == null) return;
  researchQueue = Named("ResearchExpanded.RPEComponent")!;
  Sync(nameof(SetPanelQueue));
  foreach (var click in new[] { "OnClick_Node", "DrawResetButton" })
   harmony.Patch(Method(window, click), prefix: Own(nameof(QueueEnter)), finalizer: Own(nameof(QueueLeft)));
 }

 static List<string>? Queued() => Component(researchQueue!) is object queue ? (List<string>?)Read(queue, "ResearchQueue") : null;

 static void QueueEnter(out List<string>? __state) => __state = Capturing ? Queued()?.ToList() : null;

 static void QueueLeft(List<string>? __state) {
  if (__state == null || !(Queued() is List<string> queue) || queue.SequenceEqual(__state)) return;
  var wanted = queue.ToList();
  queue.Clear(); queue.AddRange(__state);
  SetPanelQueue(wanted);
 }

 static void SetPanelQueue(List<string> projects) {
  if (!(Queued() is List<string> queue)) return;
  queue.Clear(); queue.AddRange(projects ?? new List<string>());
 }

 // ---- Superhero genes: the switch for using resource packs --------------------------------

 static Type? heroResource;

 static void ResourcePacks() {
  var gizmo = Named("SuperHeroGenesBase.GeneGizmo_ResourceGene"); if (gizmo == null) return;
  heroResource = Named("SuperHeroGenesBase.ResourceGene")!;
  Sync(nameof(SetResourcePacks));
  Controls(Method(gizmo, "DrawHeader"), nameof(PacksEnter));
 }

 static void PacksEnter(object __instance, out List<Shared>? __state) => __state = SharedEnter(() => {
  var targets = new List<(object?, FieldInfo, Action<object>)>();
  if (Read(__instance, "gene") is Gene gene && heroResource!.IsInstanceOfType(gene))
   targets.Add((gene, Field(heroResource, "resourcePacksAllowed"), v => SetResourcePacks(gene.pawn, gene.def, (bool)v)));
  return targets;
 });

 static void SetResourcePacks(Pawn pawn, GeneDef def, bool allowed) {
  if (pawn?.genes?.GenesListForReading.FirstOrDefault(g => g.def == def && heroResource!.IsInstanceOfType(g)) is Gene gene) Field(heroResource!, "resourcePacksAllowed").SetValue(gene, allowed);
 }

 // ---- Vanilla Quests Expanded: the drone self-repair column -------------------------------

 static Type? droneComp;

 static void DroneRepair() {
  var column = Named("VanillaQuestsExpandedDroneFactory.PawnColumnWorker_AutoRepair"); if (column == null) return;
  droneComp = Named("VanillaQuestsExpandedDroneFactory.CompDrone")!;
  Sync(nameof(SetDroneRepair));
  Prefix(column, "SetValue", nameof(DroneRepairPrefix));
 }

 static bool DroneRepairPrefix(Pawn __0, bool __1) {
  if (!Capturing) return true;
  SetDroneRepair(__0, __1);
  return false;
 }

 static void SetDroneRepair(Pawn drone, bool value) {
  if (drone?.AllComps.FirstOrDefault(droneComp!.IsInstanceOfType) is ThingComp comp) Field(droneComp!, "autoRepair").SetValue(comp, value);
 }

 // ---- Vanilla Expanded Framework: hiring mercenaries at the comms console -----------------
 // The window opens for everyone, and Confirm took the silver and dropped the mercenaries only on the computer of
 // the player who pressed it; ending a contract early was the same.

 static Type? hireDialog, contractDialog, hireTracker, hireables;

 static void Hiring() {
  hireDialog = Named("VEF.Planet.Dialog_Hire");
  if (hireDialog == null) return;
  contractDialog = Named("VEF.Planet.Dialog_ContractInfo")!;
  hireTracker = Named("VEF.Planet.HiringContractTracker")!;
  hireables = Named("VEF.Planet.HireableSystemStaticInitialization")!;
  Sync(nameof(Hire)); Sync(nameof(EndContract));
  Prefix(hireDialog, "OnAcceptKeyPressed", nameof(HirePrefix));
  foreach (var ended in AccessTools.GetDeclaredMethods(contractDialog).Where(m => m.Name.StartsWith("<DoWindowContents>b__", StringComparison.Ordinal) && m.GetParameters().Length == 0 && m.ReturnType == typeof(void)))
   harmony.Patch(ended, prefix: Own(nameof(EndContractPrefix)));
 }

 static bool HirePrefix(Window __instance) {
  if (!Capturing) return true;
  var counts = new List<string>();
  foreach (DictionaryEntry entry in (IDictionary)Read(__instance, "hireData")!) {
   int count = (int)Read(entry.Value, "first")!;
   if (count > 0) counts.Add(((PawnKindDef)entry.Key).defName + ":" + count);
  }
  int days = (int)Read(__instance, "daysAmount")!;
  __instance.Close();
  if (days > 0 && counts.Count > 0 && Read(__instance, "curFaction") is Def faction)
   Hire((Map)Read(__instance, "targetMap")!, (string)Read(Read(__instance, "hireable"), "Key")!, faction.defName, days, counts);
  return false;
 }

 // The mod's own window does the hiring, built anew inside the shared game from what the player chose.
 static void Hire(Map map, string key, string factionName, int days, List<string> counts) {
  var tracker = Component(hireTracker!);
  if (map == null || tracker == null || ((IList)Read(tracker, "pawns")!).Count > 0) return;
  var hireable = ((IEnumerable)AccessTools.Field(hireables, "Hireables").GetValue(null)!).Cast<object>().FirstOrDefault(h => (string?)Read(h, "Key") == key);
  var faction = ((IEnumerable?)hireable)?.Cast<Def>().FirstOrDefault(d => d.defName == factionName);
  if (faction == null) return;
  var dialog = (Window)FormatterServices.GetUninitializedObject(hireDialog!);
  var field = Field(hireDialog!, "hireData");
  var chosen = (IDictionary)Activator.CreateInstance(field.FieldType)!;
  var pair = field.FieldType.GetGenericArguments()[1];
  foreach (var entry in counts) {
   var parts = entry.Split(':');
   if (DefDatabase<PawnKindDef>.GetNamedSilentFail(parts[0]) is PawnKindDef kind) chosen[kind] = Activator.CreateInstance(pair, int.Parse(parts[1]), "");
  }
  field.SetValue(dialog, chosen);
  Field(hireDialog!, "targetMap").SetValue(dialog, map);
  Field(hireDialog!, "hireable").SetValue(dialog, hireable);
  Field(hireDialog!, "curFaction").SetValue(dialog, faction);
  Field(hireDialog!, "daysAmount").SetValue(dialog, days);
  Field(hireDialog!, "riskMultiplier").SetValue(dialog, Method(hireTracker!, "GetFactorForHireable").Invoke(tracker, new[] { hireable }));
  int silver = map.listerThings.ThingsOfDef(ThingDefOf.Silver).Where(x => !x.Position.Fogged(x.Map) && (map.areaManager.Home[x.Position] || x.IsInAnyStorage())).Sum(x => x.stackCount);
  if (chosen.Count == 0 || (float)AccessTools.Property(hireDialog, "CostFinal").GetValue(dialog)! > silver) {
   Messages.Message("NotEnoughSilver".Translate(), MessageTypeDefOf.RejectInput, false);
   return;
  }
  Method(hireDialog!, "OnAcceptKeyPressed").Invoke(dialog, null);
 }

 static bool EndContractPrefix(Window __instance) {
  if (!Capturing) return true;
  __instance.Close();
  EndContract();
  return false;
 }

 static void EndContract() { if (Component(hireTracker!) is object tracker) Field(hireTracker!, "endTicks").SetValue(tracker, Find.TickManager.TicksAbs); }

 // ---- Vanilla Expanded Framework: the window that adds a missing faction -----------------
 // It opens for every player after a game with a newly added faction mod is loaded, and each button changed the world
 // of the player who pressed it. The buttons are commands now, and the window of the others closes once it is done.

 static Type? factionDialog, factionDefExtension;
 static MethodInfo? spawnBare, spawnBased;

 static void NewFactions() {
  factionDialog = Named("VEF.Factions.Dialog_NewFactionSpawning");
  if (factionDialog == null) return;
  var utility = Named("VEF.Factions.NewFactionSpawningUtility")!;
  factionDefExtension = Named("VEF.Factions.FactionDefExtension")!;
  spawnBare = Method(utility, "SpawnWithoutSettlements");
  spawnBased = Method(utility, "SpawnWithSettlements");
  Sync(nameof(AddFaction)); Sync(nameof(IgnoreFaction));
  Prefix(factionDialog, "SpawnWithoutBases", nameof(SpawnBarePrefix));
  Prefix(factionDialog, "Ignore", nameof(IgnoreFactionPrefix));
  Prefix(factionDialog, "DoWindowContents", nameof(FactionDialogPrefix));
  Prefix(Named("VEF.Factions.Dialog_NewFactionSpawningSettlements")!, "OpenDialog", nameof(SettlementCountPrefix));
 }

 static FactionDef DialogFaction(object dialog) => (FactionDef)Read(dialog, "factionDef")!;

 static bool FactionAdded(FactionDef def) {
  if (!Find.FactionManager.AllFactions.Any(f => f.def == def)) return false;
  var extension = Method(factionDefExtension!, "Get", new[] { typeof(Def) }).Invoke(null, new object[] { def })!;
  var forced = Read(extension, "forcedFactionData")!;
  return !((bool)Read(forced, "forcePlayerToAddFactionIfMissing")! && (bool)Method(forced.GetType(), "UnderRequiredGameplayFactionCount", new[] { typeof(FactionDef) }).Invoke(forced, new object[] { def })!);
 }

 static bool SpawnBarePrefix(Window __instance) {
  if (!Capturing) return true;
  AddFaction(DialogFaction(__instance).defName, false, 0, 0);
  __instance.Close();
  return false;
 }

 static void SettlementCountPrefix(ref Action<int, int> __0) {
  if (!Capturing || !(__0.Target is Window dialog) || !factionDialog!.IsInstanceOfType(dialog)) return;
  string def = DialogFaction(dialog).defName;
  __0 = (amount, distance) => { AddFaction(def, true, amount, distance); dialog.Close(); };
 }

 static bool IgnoreFactionPrefix(Window __instance) {
  if (!Capturing) return true;
  IgnoreFaction(DialogFaction(__instance).defName);
  __instance.Close();
  return false;
 }

 static bool FactionDialogPrefix(Window __instance) {
  if (!Capturing) return true;
  var def = DialogFaction(__instance);
  bool ignored = Component(Named("VEF.Factions.NewFactionSpawningState")!) is object state && (bool)Call(state, "IsIgnored", def)!;
  if (!ignored && !FactionAdded(def)) return true;
  __instance.Close();
  return false;
 }

 static void AddFaction(string defName, bool settlements, int amount, int distance) {
  var def = DefDatabase<FactionDef>.GetNamedSilentFail(defName);
  if (def == null || FactionAdded(def)) return;
  if (!settlements) { spawnBare!.Invoke(null, new object[] { def }); return; }
  var args = new object[] { def, amount, distance, 0 };
  spawnBased!.Invoke(null, args);
  if (amount > 0 && (int)args[3] <= 0) Messages.Message("VanillaFactionsExpanded.FactionMessageFailedFull".Translate(), MessageTypeDefOf.RejectInput, false);
 }

 static void IgnoreFaction(string defName) {
  if (DefDatabase<FactionDef>.GetNamedSilentFail(defName) is FactionDef def && Component(Named("VEF.Factions.NewFactionSpawningState")!) is object state)
   Method(state.GetType(), "Ignore", new[] { typeof(FactionDef) }).Invoke(state, new object[] { def });
 }

 // An order given from a button becomes a command: the mods' postfixes ran at the click as well, and Traits
 // then remembered an order the pawn had not got (absent-minded pawns roll to drop the remembered one).
 static void OrderConsequences() {
  if (Named("VanillaTraitsExpanded.TryTakeOrderedJob_Patch") is Type traits) Prefix(traits, "Postfix", nameof(OnlyShared));
  if (Named("VEF.Pawns.VanillaExpandedFramework_Pawn_RelationsTracker_SetPregnancyApproach_Patch") is Type approach)
   Prefix(approach, "Postfix", nameof(OnlyShared));
 }

 // At the click the bill does not exist yet (the command makes it), and the mod's postfix threw.
 static void AndroidBill() {
  if (Named("VREAndroids.HealthCardUtility_CreateSurgeryBill_Patch") is Type type) Prefix(type, "Postfix", nameof(BillMade));
 }

 static bool BillMade(Bill_Medical __0) => __0 != null;

 // ---- Alpha Memes: the windows that change the style of buildings --------------------------

 static void StyleWindows() {
  var found = new[] { "Dialog_ChangeStyles", "Dialog_ChangeStyles_Area", "Dialog_ChangeStyles_Swap_Second" }.Select(n => Named("AlphaMemes." + n)).Where(t => t != null).ToList();
  if (found.Count == 0) return;
  Sync(nameof(SetStyles));
  foreach (var window in found) harmony.Patch(Method(window!, "DoWindowContents"), prefix: Own(nameof(StylesDrawing)), postfix: Own(nameof(StylesDrawn)));
 }

 static void StylesDrawing(object __instance, out List<(Thing thing, ThingStyleDef? style)>? __state) {
  __state = null;
  // The buttons answer the mouse only, and the window may hold every building of an area.
  if (!Capturing || Event.current == null || Event.current.type != EventType.MouseDown && Event.current.type != EventType.MouseUp) return;
  var things = Read(__instance, "thingsToChange") is IEnumerable<Thing> many ? many : new[] { (Thing)Read(__instance, "thingToChange")! };
  __state = things.Where(t => t != null).Select(t => (t, (ThingStyleDef?)t.StyleDef)).ToList();
 }

 // The click is taken back here and sent: every computer then changes the same buildings.
 static void StylesDrawn(List<(Thing thing, ThingStyleDef? style)>? __state) {
  if (__state == null) return;
  var changed = new List<Thing>(); var styles = new List<string>();
  foreach (var (thing, before) in __state) {
   var after = thing.StyleDef;
   if (after == before) continue;
   changed.Add(thing); styles.Add(after?.defName ?? "");
   Restyle(thing, before);
  }
  if (changed.Count > 0) SetStyles(changed, styles);
 }

 static void SetStyles(List<Thing> things, List<string> styles) {
  if (things == null || styles == null) return;
  for (int i = 0; i < things.Count && i < styles.Count; i++)
   if (things[i] != null && !things[i].Destroyed) Restyle(things[i], styles[i].Length == 0 ? null : DefDatabase<ThingStyleDef>.GetNamedSilentFail(styles[i]));
 }

 static void Restyle(Thing thing, ThingStyleDef? style) {
  thing.StyleDef = style;
  if (thing.Spawned) thing.DirtyMapMesh(thing.Map);
 }

 // ---- VEF: the window that picks a building's look ----------------------------------------

 // It changes every selected building of the same kind, and the generic window watch only sees the first one.
 static void BuildingGraphics() {
  if (!(Named("VEF.Buildings.CompRandomBuildingGraphic") is Type comp)) return;
  Sync(nameof(SetBuildingGraphic)); Sync(nameof(ResetBuildingGraphic));
  Prefix(comp, "ChangeGraphic", nameof(GraphicPrefix));
  Prefix(comp, "ResetGraphics", nameof(GraphicResetPrefix));
 }

 // random: the game and the "another look" button, which already run on every computer.
 static bool GraphicPrefix(ThingComp __instance, bool __0, int __1) {
  if (__0 || !Capturing) return true;
  SetBuildingGraphic(__instance, __1);
  return false;
 }

 static bool GraphicResetPrefix(ThingComp __instance) { if (!Capturing) return true; ResetBuildingGraphic(__instance); return false; }

 static void SetBuildingGraphic(ThingComp comp, int index) {
  if (comp?.parent == null) return;
  Call(comp, "ChangeGraphic", false, index, false);
  if (comp.parent.Spawned) comp.parent.DirtyMapMesh(comp.parent.Map);
 }

 static void ResetBuildingGraphic(ThingComp comp) {
  if (comp?.parent == null) return;
  Call(comp, "ResetGraphics");
  if (comp.parent.Spawned) comp.parent.DirtyMapMesh(comp.parent.Map);
 }

 // ---- Drone Factory: the drone's name and the standby column ------------------------------

 static void DroneName() {
  if (!(Named("VanillaQuestsExpandedDroneFactory.Dialog_RenameDrone") is Type dialog)) return;
  Sync(nameof(RenameDrone));
  Prefix(dialog, "SetName", nameof(DroneNamePrefix));
 }

 static bool DroneNamePrefix(object __instance, string __0) {
  if (!Capturing) return true;
  if (Read(__instance, "pawn") is Pawn pawn) RenameDrone(pawn, __0);
  return false;
 }

 static void RenameDrone(Pawn pawn, string name) {
  if (pawn != null && !string.IsNullOrEmpty(name)) pawn.Name = new NameSingle(name);
 }

 static Type? standbyStation;

 static void DroneStandby() {
  var column = Named("VanillaQuestsExpandedDroneFactory.PawnColumnWorker_Standby"); if (column == null) return;
  standbyStation = Named("VanillaQuestsExpandedDroneFactory.Building_DroneStandby")!;
  Sync(nameof(OrderStandby)); Sync(nameof(OrderReactivation));
  Prefix(column, "SetValue", nameof(StandbyPrefix));
 }

 static bool StandbyPrefix(Pawn __0, bool __1) {
  if (!Capturing) return true;
  if (__0.Spawned) OrderStandby(__0, __1);
  else if (Find.Maps.SelectMany(m => m.listerBuildings.allBuildingsColonist).FirstOrDefault(b => standbyStation!.IsInstanceOfType(b) && ReferenceEquals(Read(b, "drone"), __0)) is Building station)
   OrderReactivation(station, __1);
  return false;
 }

 static void OrderStandby(Pawn drone, bool standby) {
  var job = DefDatabase<JobDef>.GetNamedSilentFail("VQE_EnterStandby");
  if (drone?.jobs == null || !drone.Spawned || job == null) return;
  if (standby) drone.jobs.TryTakeOrderedJob(JobMaker.MakeJob(job, drone), Verse.AI.JobTag.Misc);
  else if (drone.CurJobDef == job) drone.jobs.StopAll();
 }

 // The checkbox of a stored drone: ticked means "stay", unticked asks a colonist to wake it.
 static void OrderReactivation(Thing station, bool stay) {
  var def = DefDatabase<DesignationDef>.GetNamedSilentFail("VQE_ReactivateDrone");
  if (station?.Map == null || def == null) return;
  var mark = station.Map.designationManager.DesignationOn(station, def);
  if (stay) mark?.Delete();
  else if (mark == null) station.Map.designationManager.AddDesignation(new Designation(station, def));
 }

 // ---- Empire: grand ball, art exhibit and parade ----------------------------------------------

 // Their window is not the game's ritual start: "Begin" called the mod's own StartRitual on the computer of the player
 // who pressed it only, and the guests of the others never began.
 static Type? ball, exhibit, parade;

 static void Ceremonies() {
  ball = Named("VFEEmpire.LordToil_GrandBall_Wait"); if (ball == null) return;
  exhibit = Named("VFEEmpire.LordToil_ArtExhibit_Wait")!;
  parade = Named("VFEEmpire.LordToil_Parade_Wait")!;
  Sync(nameof(BeginBall)); Sync(nameof(BeginExhibit)); Sync(nameof(BeginParade));
  Prefix(ball, "StartRitual", nameof(BallPrefix));
  Prefix(exhibit, "StartRitual", nameof(ExhibitPrefix));
  Prefix(parade, "StartRitual", nameof(ParadePrefix));
 }

 static bool BallPrefix(object __instance, List<Pawn> __0) {
  if (!Capturing) return true;
  BeginBall((Pawn)Read(__instance, "bestNoble")!, __0);
  return false;
 }

 static bool ExhibitPrefix(object __instance, List<Pawn> __0, List<Pawn> __1) {
  if (!Capturing) return true;
  BeginExhibit((Pawn)Read(__instance, "bestNoble")!, __0, __1);
  return false;
 }

 static bool ParadePrefix(object __instance, RitualRoleAssignments __0) {
  if (!Capturing) return true;
  var participants = __0.Participants.ToList();
  BeginParade((Pawn)Read(__instance, "bestNoble")!, participants, participants.Where(p => __0.RoleForPawn(p, true)?.id == "guard").ToList());
  return false;
 }

 // Null when the ceremony no longer waits: another player began it, or it was called off.
 static LordToil? Waiting(Pawn noble, Type toil) {
  var current = noble?.GetLord()?.CurLordToil;
  return current != null && toil.IsInstanceOfType(current) ? current : null;
 }

 static void BeginBall(Pawn noble, List<Pawn> participants) {
  if (Waiting(noble, ball!) is LordToil toil) Method(ball!, "StartRitual").Invoke(toil, new object[] { participants });
 }

 static void BeginExhibit(Pawn noble, List<Pawn> participants, List<Pawn> presenters) {
  if (Waiting(noble, exhibit!) is LordToil toil) Method(exhibit!, "StartRitual").Invoke(toil, new object[] { participants, presenters });
 }

 // The mod's method takes the window's role table, which stays on the computer that has the window: the same steps here.
 static void BeginParade(Pawn noble, List<Pawn> participants, List<Pawn> guards) {
  if (!(Waiting(noble, parade!) is LordToil toil)) return;
  var lord = toil.lord;
  lord.AddPawns(participants);
  var job = lord.LordJob;
  var joined = (List<Pawn>)Read(job, "colonistParticipants")!;
  joined.AddRange(participants);
  foreach (var pawn in participants) {
   if (guards.Contains(pawn)) { ((List<Pawn>)Read(job, "guards")!).Add(pawn); ((List<Pawn>)Read(job, "assignedGuards")!).Add(pawn); }
   else ((List<Pawn>)Read(job, "nobles")!).Add(pawn);
   if (pawn.drafter != null) pawn.drafter.Drafted = false;
   if (!pawn.Awake()) RestUtility.WakeUp(pawn);
  }
  lord.ReceiveMemo("CeremonyStarted");
 }
}
}
